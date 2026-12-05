using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>
/// Layout-query comparison: one fixture page, a list of element ids and a list of scroll steps. After the page loads and after each
/// step the same numbers are read from the page twice: by script in Chrome for Testing (<c>getBoundingClientRect</c>,
/// <c>offsetTop</c>, <c>scrollTop</c>, <c>elementsFromPoint</c> and the rest) and by the C# web API on our engine. The two logs have the
/// same shape and are compared value by value.
/// </summary>
internal static class LayoutProbe
{
    private static readonly string[] s_scrollOps = ["scrollTo", "windowScrollTo", "windowScrollBy", "scrollIntoView"];

    public static JsonObject Load(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    // The script Chrome runs. It mirrors Snapshot below member for member.
    public static string Script(JsonObject probe)
    {
        string ids = probe["ids"]!.ToJsonString();
        string steps = probe["steps"]!.ToJsonString();
        return """
            (async () => {
              const ids = __IDS__;
              const steps = __STEPS__;
              const r3 = v => Math.round(v * 1000) / 1000;
              const name = e => e ? (e.id || e.tagName.toLowerCase()) : null;
              // The device-pixel content box Resize Observer reports for each element, in device pixels.
              // Chrome reports the device-pixel box as 0 for content it has not painted yet, so a frame passes first.
              const frame = () => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => r())));
              const devicePx = async () => { await frame(); return await devicePxNow(); };
              const devicePxNow = () => new Promise(resolve => {
                const got = {};
                const ro = new ResizeObserver(entries => {
                  for (const en of entries) { const b = en.devicePixelContentBoxSize[0]; got[en.target.id] = [b.inlineSize, b.blockSize]; }
                  ro.disconnect();
                  resolve(got);
                });
                for (const id of ids) { ro.observe(document.getElementById(id), { box: 'device-pixel-content-box' }); }
              });
              const snap = async label => {
                const px = await devicePx();
                const elements = {};
                for (const id of ids) {
                  const e = document.getElementById(id);
                  const r = e.getBoundingClientRect();
                  const cx = r.x + r.width / 2, cy = r.y + r.height / 2;
                  const inside = r.width > 0 && r.height > 0 && cx >= 0 && cy >= 0 && cx < innerWidth && cy < innerHeight;
                  elements[id] = {
                    rect: [r3(r.x), r3(r.y), r3(r.width), r3(r.height)],
                    rects: e.getClientRects().length,
                    offsetParent: name(e.offsetParent),
                    offset: [e.offsetLeft, e.offsetTop, e.offsetWidth, e.offsetHeight],
                    client: [e.clientTop, e.clientLeft, e.clientWidth, e.clientHeight],
                    scroll: [r3(e.scrollLeft), r3(e.scrollTop), e.scrollWidth, e.scrollHeight],
                    hit: inside ? name(document.elementFromPoint(cx, cy)) : null,
                    hits: inside ? document.elementsFromPoint(cx, cy).map(name).join('>') : null,
                    devicePx: px[id] || [0, 0],
                  };
                }
                const de = document.documentElement;
                return { step: label, window: { scrollX: r3(scrollX), scrollY: r3(scrollY), innerWidth, innerHeight, devicePixelRatio, rootClient: [de.clientWidth, de.clientHeight], rootScroll: [de.scrollWidth, de.scrollHeight] }, elements };
              };
              const out = [await snap('initial')];
              for (let i = 0; i < steps.length; i++) {
                const s = steps[i];
                const t = s.target ? document.getElementById(s.target) : null;
                if (s.op === 'scrollTo') { t.scrollLeft = s.left; t.scrollTop = s.top; }
                else if (s.op === 'windowScrollTo') { scrollTo({ left: s.left, top: s.top, behavior: 'instant' }); }
                else if (s.op === 'windowScrollBy') { scrollBy({ left: s.left, top: s.top, behavior: 'instant' }); }
                else if (s.op === 'scrollIntoView') { t.scrollIntoView({ block: s.block, inline: s.inline, behavior: 'instant' }); }
                out.push(await snap((i + 1) + ' ' + s.op + (s.target ? ' ' + s.target : '')));
              }
              return out;
            })()
            """.Replace("__IDS__", ids, StringComparison.Ordinal).Replace("__STEPS__", steps, StringComparison.Ordinal);
    }

    private static double R3(double v) => Math.Round(v * 1000, MidpointRounding.AwayFromZero) / 1000;

    private static JsonArray Nums(params double[] values)
    {
        var a = new JsonArray();
        foreach (double v in values)
        {
            a.Add(JsonValue.Create(v));
        }
        return a;
    }

    private static string? Name(Element? e) => e is null ? null : (e.Id.Length > 0 ? e.Id : e.LocalName);

    // The same reads as Script, through the C# API of the page's document.
    private static JsonObject Snapshot(Document document, Window window, Func<string, JsonArray> devicePx, IReadOnlyList<string> ids, string label)
    {
        var elements = new JsonObject();
        foreach (string id in ids)
        {
            Element e = document.GetElementById(id)!;
            var h = (HTMLElement)e;
            DOMRect r = e.GetBoundingClientRect();
            double cx = r.X + (r.Width / 2), cy = r.Y + (r.Height / 2);
            bool inside = r.Width > 0 && r.Height > 0 && cx >= 0 && cy >= 0 && cx < window.InnerWidth && cy < window.InnerHeight;
            elements[id] = new JsonObject
            {
                ["rect"] = Nums(R3(r.X), R3(r.Y), R3(r.Width), R3(r.Height)),
                ["rects"] = (int)e.GetClientRects().Length,
                ["offsetParent"] = Name(h.OffsetParent),
                ["offset"] = Nums(h.OffsetLeft, h.OffsetTop, h.OffsetWidth, h.OffsetHeight),
                ["client"] = Nums(e.ClientTop, e.ClientLeft, e.ClientWidth, e.ClientHeight),
                ["scroll"] = Nums(R3(e.ScrollLeft), R3(e.ScrollTop), e.ScrollWidth, e.ScrollHeight),
                ["hit"] = inside ? Name(document.ElementFromPoint(cx, cy)) : null,
                ["hits"] = inside ? string.Join('>', document.ElementsFromPoint(cx, cy).Select(Name)) : null,
                // What the layout engine hands Resize Observer for the device-pixel content box (the observer class itself is covered by unit tests).
                ["devicePx"] = devicePx(id),
            };
        }
        Element de = document.DocumentElement!;
        return new JsonObject
        {
            ["step"] = label,
            ["window"] = new JsonObject
            {
                ["scrollX"] = R3(window.ScrollX),
                ["scrollY"] = R3(window.ScrollY),
                ["innerWidth"] = window.InnerWidth,
                ["innerHeight"] = window.InnerHeight,
                ["devicePixelRatio"] = window.DevicePixelRatio,
                ["rootClient"] = Nums(de.ClientWidth, de.ClientHeight),
                ["rootScroll"] = Nums(de.ScrollWidth, de.ScrollHeight),
            },
            ["elements"] = elements,
        };
    }

    private static JsonArray DevicePx(OwrEnginePage page, string id)
    {
        MutableNode node = page.Mutable!.Root.GetElementById(id);
        if (!node.IsNull && page.Layout is { } layout && layout.TryGetResizeObservation(node, out LayoutResizeObservation o))
        {
            return Nums(o.DeviceContentWidth, o.DeviceContentHeight);
        }
        return Nums(0, 0);
    }

    private static ScrollLogicalPosition Pos(string? s) => ScrollLogicalPositionExtensions.TryParse(s, out ScrollLogicalPosition p) ? p : ScrollLogicalPosition.Start;

    public static JsonArray Ours(OwrEnginePage page, JsonObject probe)
    {
        List<string> ids = probe["ids"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        JsonArray steps = probe["steps"]!.AsArray();
        Window window = page.Context.WindowObject;
        Document document = page.Document;
        var output = new JsonArray { page.RunOnLoop(() => Snapshot(document, window, id => DevicePx(page, id), ids, "initial")) };
        int i = 0;
        foreach (JsonNode? node in steps)
        {
            JsonObject s = node!.AsObject();
            i++;
            string op = s["op"]!.GetValue<string>();
            if (!s_scrollOps.Contains(op, StringComparer.Ordinal))
            {
                throw new InvalidDataException("unknown probe step " + op);
            }
            string label = i.ToString(CultureInfo.InvariantCulture) + " " + op + (s["target"] is JsonNode t ? " " + t.GetValue<string>() : "");
            output.Add(page.RunOnLoop(() =>
            {
                Element? target = s["target"] is JsonNode tn ? document.GetElementById(tn.GetValue<string>()) : null;
                double left = s["left"]?.GetValue<double>() ?? 0, top = s["top"]?.GetValue<double>() ?? 0;
                switch (op)
                {
                    case "scrollTo":
                        target!.ScrollLeft = left;
                        target.ScrollTop = top;
                        break;
                    case "windowScrollTo":
                        _ = window.ScrollTo(left, top);
                        break;
                    case "windowScrollBy":
                        _ = window.ScrollBy(left, top);
                        break;
                    default:
                        _ = target!.ScrollIntoView(new Union<bool, ScrollIntoViewOptions>(new ScrollIntoViewOptions { Block = Pos(s["block"]?.GetValue<string>()), Inline = Pos(s["inline"]?.GetValue<string>()) }));
                        break;
                }
                return Snapshot(document, window, id => DevicePx(page, id), ids, label);
            }));
        }
        return output;
    }

    // Value-by-value comparison: numbers within the tolerance (CSS px), everything else equal. Returns one line per difference.
    public static List<string> Diff(JsonNode? expected, JsonNode? actual, double tolerance, string path = "")
    {
        var lines = new List<string>();
        Walk(expected, actual, tolerance, path, lines);
        return lines;
    }

    private static void Walk(JsonNode? e, JsonNode? a, double tol, string path, List<string> lines)
    {
        switch (e)
        {
            case JsonObject eo when a is JsonObject ao:
                foreach (KeyValuePair<string, JsonNode?> kv in eo)
                {
                    Walk(kv.Value, ao[kv.Key], tol, path + "/" + kv.Key, lines);
                }
                foreach (KeyValuePair<string, JsonNode?> kv in ao)
                {
                    if (!eo.ContainsKey(kv.Key))
                    {
                        lines.Add(path + "/" + kv.Key + ": only on our engine");
                    }
                }
                break;
            case JsonArray ea when a is JsonArray aa:
                if (ea.Count != aa.Count)
                {
                    lines.Add(path + ": " + ea.Count + " items on Chrome, " + aa.Count + " on ours");
                    break;
                }
                for (int i = 0; i < ea.Count; i++)
                {
                    Walk(ea[i], aa[i], tol, path + "[" + i + "]", lines);
                }
                break;
            case JsonValue ev when a is JsonValue av && ev.TryGetValue(out double d1) && av.TryGetValue(out double d2):
                if (Math.Abs(d1 - d2) > tol)
                {
                    lines.Add(path + ": Chrome " + d1.ToString(CultureInfo.InvariantCulture) + ", ours " + d2.ToString(CultureInfo.InvariantCulture));
                }
                break;
            default:
                if (e?.ToJsonString() != a?.ToJsonString())
                {
                    lines.Add(path + ": Chrome " + (e?.ToJsonString() ?? "null") + ", ours " + (a?.ToJsonString() ?? "null"));
                }
                break;
        }
    }

    public static async Task<int> RunAsync(string probePath, string outDir, IEngineAdapter? chrome, double tolerance, CancellationToken ct, double? dpr = null)
    {
        JsonObject probe = Load(probePath);
        string name = probe["name"]!.GetValue<string>();
        string root = Path.GetDirectoryName(Path.GetFullPath(probePath))!;
        JsonObject vp = probe["viewport"]!.AsObject();
        var spec = new PageSpec(new DirectoryResolver(root), "/" + probe["page"]!.GetValue<string>(), vp["width"]!.GetValue<int>(), vp["height"]!.GetValue<int>(), dpr ?? vp["dpr"]?.GetValue<double>() ?? 1, []);
        Directory.CreateDirectory(outDir);
        await using var ours = new OwrEngineAdapter { Scrollbars = OneRender.Layout.ScrollbarMode.Hidden };
        IEnginePage ourPage = await ours.OpenPageAsync(spec, ct).ConfigureAwait(false);
        JsonArray mine = Ours((OwrEnginePage)ourPage, probe);
        File.WriteAllText(Path.Combine(outDir, name + ".owr.json"), mine.ToJsonString(Json.Indented) + "\n");
        if (chrome is null)
        {
            Console.Out.WriteLine("ours only: " + name + ".owr.json");
            return 0;
        }
        IEnginePage chromePage = await chrome.OpenPageAsync(spec, ct).ConfigureAwait(false);
        JsonNode? theirs = await chromePage.EvaluateAsync(Script(probe), ct).ConfigureAwait(false);
        File.WriteAllText(Path.Combine(outDir, name + ".chrome.json"), theirs?.ToJsonString(Json.Indented) + "\n");
        List<string> diff = Diff(theirs, mine, tolerance);
        foreach (string line in diff)
        {
            Console.Out.WriteLine(line);
        }
        Console.Out.WriteLine(diff.Count == 0 ? "layout queries match" : diff.Count + " differences");
        return diff.Count == 0 ? 0 : 1;
    }
}
