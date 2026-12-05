using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>The observation log a trace run produces. The same shape comes from every adapter.</summary>
public sealed class TraceLog
{
    /// <summary>Format tag written to the file.</summary>
    public const string Format = "onewebruntime-trace-log/1";

    /// <summary>Trace name.</summary>
    public string Trace { get; init; } = "";
    /// <summary>Adapter label (ignored by the comparator).</summary>
    public string Engine { get; init; } = "";
    /// <summary>One entry per step, in order.</summary>
    public JsonArray Entries { get; } = [];

    /// <summary>The log as JSON.</summary>
    public JsonObject ToJson() => new() { ["format"] = Format, ["trace"] = Trace, ["engine"] = Engine, ["entries"] = Canonical(JsonNode.Parse(Entries.ToJsonString())!) };

    // Object members sorted by name, so the same observations are the same bytes whichever engine produced them and in
    // whatever order its script created the members. Entry fields keep the order the runner wrote them; arrays keep theirs.
    private static JsonNode Canonical(JsonNode n)
    {
        switch (n)
        {
            case JsonObject o:
                JsonObject sorted = [];
                foreach (KeyValuePair<string, JsonNode?> kv in System.Linq.Enumerable.OrderBy(System.Linq.Enumerable.ToList(o), k => k.Key, StringComparer.Ordinal))
                {
                    sorted[kv.Key] = kv.Value is null ? null : Canonical(kv.Value.DeepClone());
                }
                return sorted;
            case JsonArray a:
                JsonArray copy = [];
                foreach (JsonNode? x in a) { copy.Add(x is null ? null : Canonical(x.DeepClone())); }
                return copy;
            default:
                return n;
        }
    }

    /// <summary>Writes the log as indented JSON, newline terminated, so identical logs are identical bytes.</summary>
    public void Save(string path) => File.WriteAllText(path, ToJson().ToJsonString(Json.Indented) + "\n");

    /// <summary>Reads a saved log.</summary>
    public static JsonObject Load(string path) => JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException(path + " is not a trace log");
}

internal static class Json
{
    internal static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static string Quote(string s) => JsonValue.Create(s)!.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}

/// <summary>Runs a <see cref="Trace"/> on an adapter and records what it observes.</summary>
public static class TraceRunner
{
    /// <summary>Opens the trace's page on <paramref name="adapter"/>, performs every step and returns the log. Pixel captures go to <paramref name="outputDirectory"/>.</summary>
    public static async Task<TraceLog> RunAsync(Trace trace, IEngineAdapter adapter, string outputDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(trace);
        ArgumentNullException.ThrowIfNull(adapter);
        Directory.CreateDirectory(outputDirectory);
        TraceLog log = new() { Trace = trace.Name, Engine = adapter.Name };
        PageSpec spec = new(new DirectoryResolver(trace.Root), "/" + trace.Page.TrimStart('/'), trace.Width, trace.Height, trace.Dpr, PageScripts.For(trace.VirtualClock));
        IEnginePage page = await adapter.OpenPageAsync(spec, cancellationToken).ConfigureAwait(false);
        await using (page.ConfigureAwait(false))
        {
            double px = 0, py = 0;
            int buttons = 0;
            foreach (TraceStep step in trace.Steps)
            {
                JsonObject entry = new() { ["step"] = step.Index, ["op"] = step.Op };
                try
                {
                    switch (step.Op)
                    {
                        case "move":
                        case "down":
                        case "up":
                        case "click":
                        {
                            (px, py) = await ResolvePointAsync(page, step, px, py, cancellationToken).ConfigureAwait(false);
                            entry["point"] = new JsonObject { ["x"] = px, ["y"] = py };
                            int button = ButtonOf(step.Str("button"));
                            int mask = button switch { 0 => 1, 1 => 4, _ => 2 };
                            Modifiers mods = step.Mods();
                            if (step.Op == "move")
                            {
                                await page.DispatchAsync(new MouseInput(MouseKind.Move, px, py, 0, buttons, 0, mods), cancellationToken).ConfigureAwait(false);
                            }
                            else
                            {
                                int count = (int)(step.Num("count") ?? 1);
                                if (step.Op == "click") { await page.DispatchAsync(new MouseInput(MouseKind.Move, px, py, 0, buttons, 0, mods), cancellationToken).ConfigureAwait(false); }
                                if (step.Op != "up")
                                {
                                    buttons |= mask;
                                    await page.DispatchAsync(new MouseInput(MouseKind.Down, px, py, button, buttons, count, mods), cancellationToken).ConfigureAwait(false);
                                }
                                if (step.Op != "down")
                                {
                                    buttons &= ~mask;
                                    await page.DispatchAsync(new MouseInput(MouseKind.Up, px, py, button, buttons, count, mods), cancellationToken).ConfigureAwait(false);
                                }
                            }
                            await SettleAsync(page, cancellationToken).ConfigureAwait(false);
                            break;
                        }
                        case "wheel":
                        {
                            (px, py) = await ResolvePointAsync(page, step, px, py, cancellationToken).ConfigureAwait(false);
                            entry["point"] = new JsonObject { ["x"] = px, ["y"] = py };
                            await page.DispatchAsync(new WheelInput(px, py, step.Num("dx") ?? 0, step.Num("dy") ?? 0, step.Mods()), cancellationToken).ConfigureAwait(false);
                            await SettleAsync(page, cancellationToken).ConfigureAwait(false);
                            break;
                        }
                        case "focus":
                            await page.EvaluateAsync($"__owr.focus({Json.Quote(step.Str("target")!)})", cancellationToken).ConfigureAwait(false);
                            await SettleAsync(page, cancellationToken).ConfigureAwait(false);
                            break;
                        case "type":
                            foreach (Rune r in step.Str("text")!.EnumerateRunes())
                            {
                                KeyInput[] pair = Keys.ForText(r.ToString(), step.Mods());
                                foreach (KeyInput k in pair) { await page.DispatchAsync(k, cancellationToken).ConfigureAwait(false); }
                            }
                            await SettleAsync(page, cancellationToken).ConfigureAwait(false);
                            break;
                        case "key":
                            foreach (KeyInput k in Keys.ForKey(step.Str("key")!, step.Mods())) { await page.DispatchAsync(k, cancellationToken).ConfigureAwait(false); }
                            await SettleAsync(page, cancellationToken).ConfigureAwait(false);
                            break;
                        case "advance":
                            await page.EvaluateAsync(string.Create(CultureInfo.InvariantCulture, $"__owr.advance({step.Num("ms")!.Value})"), cancellationToken).ConfigureAwait(false);
                            break;
                        case "wait":
                            entry["satisfied"] = await WaitAsync(page, trace, step, cancellationToken).ConfigureAwait(false);
                            break;
                        case "eval":
                            entry["value"] = await page.EvaluateAsync(step.Str("expr")!, cancellationToken).ConfigureAwait(false);
                            if (step.Str("label") is string l) { entry["label"] = l; }
                            break;
                        case "snapshot":
                            await SnapshotAsync(page, step, entry, outputDirectory, trace.Name, cancellationToken).ConfigureAwait(false);
                            break;
                        default:
                            throw new InvalidOperationException(step.Op);
                    }
                }
                catch (PageScriptException e)
                {
                    entry["error"] = e.Message;
                }
                log.Entries.Add(entry);
            }
        }
        return log;
    }

    private static int ButtonOf(string? name) => name switch { null or "left" => 0, "middle" => 1, "right" => 2, _ => throw new TraceFormatException($"unknown button {name}") };

    private static async Task<(double, double)> ResolvePointAsync(IEnginePage page, TraceStep step, double lastX, double lastY, CancellationToken ct)
    {
        if (step.Str("target") is string target)
        {
            JsonNode? p = await page.EvaluateAsync($"__owr.point({Json.Quote(target)})", ct).ConfigureAwait(false);
            return p is JsonObject o ? (Number(o["x"], lastX), Number(o["y"], lastY)) : (lastX, lastY);
        }
        return (step.Num("x") ?? lastX, step.Num("y") ?? lastY);
    }

    // Numbers come back as integers or doubles depending on the adapter; read either.
    private static double Number(JsonNode? n, double fallback) => n is null ? fallback : double.Parse(n.ToJsonString(), CultureInfo.InvariantCulture);

    // A macrotask boundary after input, so handlers and the microtasks they queue are done before the next step.
    private static async Task SettleAsync(IEnginePage page, CancellationToken ct) => await page.EvaluateAsync("__owr.settle()", ct).ConfigureAwait(false);

    private static async Task<bool> WaitAsync(IEnginePage page, Trace trace, TraceStep step, CancellationToken ct)
    {
        double budget = step.Num("timeoutMs") ?? 2000;
        string expr = "!!(" + step.Str("until")! + ")";
        for (double spent = 0; ; spent += 16)
        {
            JsonNode? v = await page.EvaluateAsync(expr, ct).ConfigureAwait(false);
            if (v is not null && v.GetValue<bool>()) { return true; }
            if (spent >= budget) { return false; }
            if (trace.VirtualClock) { await page.EvaluateAsync("__owr.advance(16)", ct).ConfigureAwait(false); }
            else { await Task.Delay(16, ct).ConfigureAwait(false); }
        }
    }

    private static async Task SnapshotAsync(IEnginePage page, TraceStep step, JsonObject entry, string outDir, string traceName, CancellationToken ct)
    {
        string label = step.Str("label") ?? string.Create(CultureInfo.InvariantCulture, $"step{step.Index}");
        entry["label"] = label;
        JsonObject spec = step.Raw["observe"] is JsonObject given ? (JsonObject)JsonNode.Parse(given.ToJsonString())! : new JsonObject { ["dom"] = true, ["events"] = true };
        JsonNode? seen = await page.EvaluateAsync("__owr.observe(" + spec.ToJsonString() + ")", ct).ConfigureAwait(false);
        if (seen is JsonObject o)
        {
            foreach (KeyValuePair<string, JsonNode?> kv in System.Linq.Enumerable.ToArray(o))
            {
                o.Remove(kv.Key);
                entry[kv.Key] = kv.Value;
            }
        }
        if (step.Flag("pixels", false))
        {
            PixelBuffer px = await page.CaptureAsync(ct).ConfigureAwait(false);
            string file = string.Create(CultureInfo.InvariantCulture, $"{traceName}.{step.Index:D2}-{Sanitize(label)}.png");
            File.WriteAllBytes(Path.Combine(outDir, file), Png.Encode(px));
            entry["pixels"] = file;
        }
    }

    private static string Sanitize(string s)
    {
        StringBuilder b = new();
        foreach (char c in s) { b.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-'); }
        return b.ToString();
    }
}

/// <summary>Key descriptions for the keys traces name (US layout).</summary>
internal static class Keys
{
    private static readonly Dictionary<string, (string Code, int KeyCode, string Text)> Named = new(StringComparer.Ordinal)
    {
        ["Enter"] = ("Enter", 13, "\r"), ["Tab"] = ("Tab", 9, ""), ["Escape"] = ("Escape", 27, ""), ["Backspace"] = ("Backspace", 8, ""),
        ["Delete"] = ("Delete", 46, ""), ["ArrowLeft"] = ("ArrowLeft", 37, ""), ["ArrowUp"] = ("ArrowUp", 38, ""),
        ["ArrowRight"] = ("ArrowRight", 39, ""), ["ArrowDown"] = ("ArrowDown", 40, ""), ["Home"] = ("Home", 36, ""),
        ["End"] = ("End", 35, ""), ["PageUp"] = ("PageUp", 33, ""), ["PageDown"] = ("PageDown", 34, ""), [" "] = ("Space", 32, " "),
        ["Shift"] = ("ShiftLeft", 16, ""), ["Control"] = ("ControlLeft", 17, ""), ["Alt"] = ("AltLeft", 18, ""), ["Meta"] = ("MetaLeft", 91, ""),
    };

    internal static KeyInput[] ForKey(string key, Modifiers mods)
    {
        if (Named.TryGetValue(key, out var k))
        {
            return [new KeyInput(true, key, k.Code, k.Text, k.KeyCode, mods), new KeyInput(false, key, k.Code, "", k.KeyCode, mods)];
        }
        if (key.Length == 1) { return ForText(key, mods); }
        throw new TraceFormatException($"unknown key \"{key}\"");
    }

    internal static KeyInput[] ForText(string ch, Modifiers mods)
    {
        if (Named.TryGetValue(ch, out var named) && ch == " ") { return [new KeyInput(true, ch, named.Code, ch, named.KeyCode, mods), new KeyInput(false, ch, named.Code, "", named.KeyCode, mods)]; }
        char c = ch[0];
        string code;
        int keyCode;
        if (ch.Length == 1 && char.IsAsciiLetter(c)) { code = "Key" + char.ToUpperInvariant(c); keyCode = char.ToUpperInvariant(c); }
        else if (ch.Length == 1 && char.IsAsciiDigit(c)) { code = "Digit" + c; keyCode = c; }
        else { code = ""; keyCode = 0; }
        return [new KeyInput(true, ch, code, ch, keyCode, mods), new KeyInput(false, ch, code, "", keyCode, mods)];
    }
}
