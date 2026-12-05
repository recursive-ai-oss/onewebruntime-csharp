using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>A trace file is malformed.</summary>
public sealed class TraceFormatException : Exception
{
    /// <summary>Creates the exception.</summary>
    public TraceFormatException(string message) : base(message) { }
    /// <summary>Creates the exception.</summary>
    public TraceFormatException() { }
    /// <summary>Creates the exception.</summary>
    public TraceFormatException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>One step of a trace: an <c>op</c> and its fields. See docs/oracle-traces.md.</summary>
public sealed class TraceStep
{
    internal static readonly string[] Ops = ["click", "move", "down", "up", "type", "key", "wheel", "focus", "wait", "advance", "eval", "snapshot"];

    internal TraceStep(int index, string op, JsonObject raw) { Index = index; Op = op; Raw = raw; }

    /// <summary>Position in the trace, from 0.</summary>
    public int Index { get; }
    /// <summary>The operation.</summary>
    public string Op { get; }
    /// <summary>The step as written.</summary>
    public JsonObject Raw { get; }

    /// <summary>A string field, or null.</summary>
    public string? Str(string name) => Raw[name] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    /// <summary>A number field, or null.</summary>
    public double? Num(string name) => Raw[name] is JsonValue v && v.TryGetValue(out double d) ? d : null;

    /// <summary>A boolean field, or the default.</summary>
    public bool Flag(string name, bool fallback) => Raw[name] is JsonValue v && v.TryGetValue(out bool b) ? b : fallback;

    /// <summary>The modifiers named in the <c>modifiers</c> array.</summary>
    public Modifiers Mods()
    {
        Modifiers m = Modifiers.None;
        if (Raw["modifiers"] is JsonArray a)
        {
            foreach (JsonNode? n in a)
            {
                m |= (n?.GetValue<string>().ToUpperInvariant()) switch
                {
                    "ALT" => Modifiers.Alt,
                    "CONTROL" or "CTRL" => Modifiers.Control,
                    "META" => Modifiers.Meta,
                    "SHIFT" => Modifiers.Shift,
                    _ => throw new TraceFormatException($"step {Index}: unknown modifier {n}"),
                };
            }
        }
        return m;
    }
}

/// <summary>A declarative script of page interaction and observation, runnable on any <see cref="IEngineAdapter"/>.</summary>
public sealed class Trace
{
    /// <summary>Trace name (file name without extension unless the file says otherwise).</summary>
    public string Name { get; private set; } = "";
    /// <summary>Directory the page and its assets are served from.</summary>
    public string Root { get; private set; } = "";
    /// <summary>The page, relative to <see cref="Root"/>.</summary>
    public string Page { get; private set; } = "index.html";
    /// <summary>Viewport width in CSS pixels.</summary>
    public int Width { get; private set; } = 800;
    /// <summary>Viewport height in CSS pixels.</summary>
    public int Height { get; private set; } = 600;
    /// <summary>Device pixel ratio.</summary>
    public double Dpr { get; private set; } = 1;
    /// <summary>True when timers and frames run on the virtual clock the <c>advance</c> step moves.</summary>
    public bool VirtualClock { get; private set; }
    /// <summary>The steps.</summary>
    public IReadOnlyList<TraceStep> Steps { get; private set; } = [];

    /// <summary>Loads a trace file; <c>root</c> in the file is relative to the file's directory (default: that directory).</summary>
    public static Trace Load(string path)
    {
        string full = Path.GetFullPath(path);
        return Parse(File.ReadAllText(full), Path.GetDirectoryName(full)!, Path.GetFileNameWithoutExtension(full));
    }

    /// <summary>Parses a trace from JSON text.</summary>
    public static Trace Parse(string json, string baseDirectory, string defaultName)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonObject o;
        try
        {
            o = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                ?? throw new TraceFormatException("a trace is a JSON object");
        }
        catch (JsonException e)
        {
            throw new TraceFormatException("not valid JSON: " + e.Message, e);
        }
        Trace t = new()
        {
            Name = o["name"]?.GetValue<string>() ?? defaultName,
            Root = Path.GetFullPath(Path.Combine(baseDirectory, o["root"]?.GetValue<string>() ?? ".")),
            Page = o["page"]?.GetValue<string>() ?? "index.html",
            VirtualClock = (o["clock"]?.GetValue<string>() ?? "real") switch
            {
                "virtual" => true,
                "real" => false,
                string other => throw new TraceFormatException($"clock must be \"real\" or \"virtual\", not \"{other}\""),
            },
        };
        if (o["viewport"] is JsonObject vp)
        {
            t.Width = vp["width"]?.GetValue<int>() ?? t.Width;
            t.Height = vp["height"]?.GetValue<int>() ?? t.Height;
            t.Dpr = vp["dpr"]?.GetValue<double>() ?? t.Dpr;
        }
        if (t.Width is < 1 or > 8192 || t.Height is < 1 or > 8192 || !(t.Dpr is >= 0.5 and <= 4))
        {
            throw new TraceFormatException("viewport must be 1..8192 CSS pixels each way with dpr 0.5..4");
        }
        List<TraceStep> steps = [];
        foreach (JsonNode? n in o["steps"] as JsonArray ?? throw new TraceFormatException("steps is required"))
        {
            int i = steps.Count;
            JsonObject s = n as JsonObject ?? throw new TraceFormatException($"step {i} is not an object");
            string op = s["op"]?.GetValue<string>() ?? throw new TraceFormatException($"step {i} has no op");
            if (!TraceStep.Ops.Contains(op, StringComparer.Ordinal))
            {
                throw new TraceFormatException($"step {i}: unknown op \"{op}\" (known: {string.Join(", ", TraceStep.Ops)})");
            }
            TraceStep step = new(i, op, s);
            Validate(step);
            steps.Add(step);
        }
        t.Steps = steps;
        return t;
    }

    private static void Validate(TraceStep s)
    {
        bool point = s.Str("target") is not null || (s.Num("x") is not null && s.Num("y") is not null);
        string? need = s.Op switch
        {
            "click" or "move" or "down" or "up" or "wheel" => point ? null : "target or x and y",
            "focus" => s.Str("target") is null ? "target" : null,
            "type" => s.Str("text") is null ? "text" : null,
            "key" => s.Str("key") is null ? "key" : null,
            "wait" => s.Str("until") is null ? "until" : null,
            "advance" => s.Num("ms") is null ? "ms" : null,
            "eval" => s.Str("expr") is null ? "expr" : null,
            _ => null,
        };
        if (need is not null) { throw new TraceFormatException($"step {s.Index} ({s.Op}) needs {need}"); }
    }

    internal static string Describe(TraceStep s) => string.Create(CultureInfo.InvariantCulture, $"{s.Index} {s.Op}");
}
