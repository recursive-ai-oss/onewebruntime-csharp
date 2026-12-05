using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace RecursiveAI.OneWebRuntime.Build.Npm;

/// <summary>One resolved package in the lock file.</summary>
internal sealed class LockPackage
{
    public required string Name { get; init; }

    public required string Version { get; init; }

    public required string Resolved { get; init; }

    public required string Integrity { get; init; }

    /// <summary>Dependency name to the locked version this package uses (regular, optional and peer links that were resolved).</summary>
    public SortedDictionary<string, string> Dependencies { get; } = new(StringComparer.Ordinal);

    public string Key => Name + "@" + Version;
}

/// <summary>What the app asked for and what it got: a deterministic, reviewable record that makes rebuilds reproducible.</summary>
internal sealed class Lockfile
{
    public const int CurrentVersion = 1;
    private const int MaxBytes = 64 * 1024 * 1024;

    /// <summary>Root dependency name to (requested range, locked version).</summary>
    public SortedDictionary<string, (string Range, string Version)> Roots { get; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, LockPackage> Packages { get; } = new(StringComparer.Ordinal);

    public string ToJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, NewLine = "\n", Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteNumber("lockfileVersion", CurrentVersion);
            w.WriteStartObject("roots");
            foreach (var (name, r) in Roots)
            {
                w.WriteStartObject(name);
                w.WriteString("range", r.Range);
                w.WriteString("version", r.Version);
                w.WriteEndObject();
            }

            w.WriteEndObject();
            w.WriteStartObject("packages");
            foreach (var (key, p) in Packages)
            {
                w.WriteStartObject(key);
                w.WriteString("resolved", p.Resolved);
                w.WriteString("integrity", p.Integrity);
                if (p.Dependencies.Count > 0)
                {
                    w.WriteStartObject("dependencies");
                    foreach (var (dn, dv) in p.Dependencies)
                    {
                        w.WriteString(dn, dv);
                    }

                    w.WriteEndObject();
                }

                w.WriteEndObject();
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray()) + "\n";
    }

    /// <summary>Parses a lock file. Returns null (with a reason) when it is not a lock file of this version.</summary>
    public static Lockfile? TryParse(string json, out string? problem)
    {
        problem = null;
        if (json.Length > MaxBytes)
        {
            problem = "the lock file is larger than " + MaxBytes + " bytes";
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("lockfileVersion", out JsonElement ver) || ver.ValueKind != JsonValueKind.Number || ver.GetInt32() != CurrentVersion)
            {
                problem = "unsupported lockfileVersion";
                return null;
            }

            var lf = new Lockfile();
            foreach (JsonProperty r in root.GetProperty("roots").EnumerateObject())
            {
                lf.Roots[r.Name] = (r.Value.GetProperty("range").GetString()!, r.Value.GetProperty("version").GetString()!);
            }

            foreach (JsonProperty p in root.GetProperty("packages").EnumerateObject())
            {
                int at = p.Name.LastIndexOf('@');
                if (at <= 0)
                {
                    problem = "bad package key '" + p.Name + "'";
                    return null;
                }

                var lp = new LockPackage
                {
                    Name = p.Name[..at],
                    Version = p.Name[(at + 1)..],
                    Resolved = p.Value.GetProperty("resolved").GetString()!,
                    Integrity = p.Value.GetProperty("integrity").GetString()!,
                };
                if (p.Value.TryGetProperty("dependencies", out JsonElement deps))
                {
                    foreach (JsonProperty d in deps.EnumerateObject())
                    {
                        lp.Dependencies[d.Name] = d.Value.GetString()!;
                    }
                }

                lf.Packages[p.Name] = lp;
            }

            return lf;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or NullReferenceException)
        {
            problem = e.Message;
            return null;
        }
    }

    /// <summary>True when every root and every dependency link points at a package in the file.</summary>
    public bool IsClosed()
    {
        foreach (var (name, r) in Roots)
        {
            if (!Packages.ContainsKey(name + "@" + r.Version))
            {
                return false;
            }
        }

        foreach (LockPackage p in Packages.Values)
        {
            foreach (var (dn, dv) in p.Dependencies)
            {
                if (!Packages.ContainsKey(dn + "@" + dv))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
