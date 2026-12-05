using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Build.Npm;

/// <summary>A semantic version (semver.org 2.0.0): <c>major.minor.patch[-prerelease][+build]</c>. Build metadata is parsed and ignored for ordering.</summary>
internal sealed class SemVer : IComparable<SemVer>, IEquatable<SemVer>
{
    public SemVer(long major, long minor, long patch, string[]? prerelease = null)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        Prerelease = prerelease ?? [];
    }

    public long Major { get; }

    public long Minor { get; }

    public long Patch { get; }

    /// <summary>The dot-separated prerelease identifiers; empty for a release.</summary>
    public string[] Prerelease { get; }

    public bool IsPrerelease => Prerelease.Length > 0;

    /// <summary>Parses a full version. A leading <c>v</c> or <c>=</c> is accepted, as the npm docs describe for versions in ranges.</summary>
    public static bool TryParse(string? text, out SemVer version)
    {
        version = null!;
        if (text is null || text.Length > 256)
        {
            return false;
        }

        string s = text.Trim();
        if (s.StartsWith('=') || s.StartsWith('v') || s.StartsWith('V'))
        {
            s = s[1..];
        }

        int plus = s.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            s = s[..plus];
        }

        string[] pre = [];
        int dash = s.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            pre = s[(dash + 1)..].Split('.');
            s = s[..dash];
            foreach (string id in pre)
            {
                if (!ValidIdentifier(id))
                {
                    return false;
                }
            }
        }

        string[] parts = s.Split('.');
        if (parts.Length != 3 || !TryNumber(parts[0], out long a) || !TryNumber(parts[1], out long b) || !TryNumber(parts[2], out long c))
        {
            return false;
        }

        version = new SemVer(a, b, c, pre);
        return true;
    }

    public static SemVer Parse(string text) =>
        TryParse(text, out SemVer v) ? v : throw new FormatException("Not a semantic version: " + text);

    internal static bool TryNumber(string s, out long value)
    {
        value = 0;
        if (s.Length == 0 || s.Length > 15)
        {
            return false;
        }

        foreach (char ch in s)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        value = long.Parse(s, CultureInfo.InvariantCulture);
        return true;
    }

    private static bool ValidIdentifier(string id)
    {
        if (id.Length == 0)
        {
            return false;
        }

        foreach (char ch in id)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch == '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Precedence per semver.org §11.</summary>
    public int CompareTo(SemVer? other)
    {
        if (other is null)
        {
            return 1;
        }

        int c = Major.CompareTo(other.Major);
        if (c != 0)
        {
            return c;
        }

        c = Minor.CompareTo(other.Minor);
        if (c != 0)
        {
            return c;
        }

        c = Patch.CompareTo(other.Patch);
        if (c != 0)
        {
            return c;
        }

        if (Prerelease.Length == 0 && other.Prerelease.Length == 0)
        {
            return 0;
        }

        if (Prerelease.Length == 0)
        {
            return 1;
        }

        if (other.Prerelease.Length == 0)
        {
            return -1;
        }

        int n = Math.Min(Prerelease.Length, other.Prerelease.Length);
        for (int i = 0; i < n; i++)
        {
            string x = Prerelease[i], y = other.Prerelease[i];
            bool xn = TryNumber(x, out long xv), yn = TryNumber(y, out long yv);
            c = xn && yn ? xv.CompareTo(yv) : xn ? -1 : yn ? 1 : string.CompareOrdinal(x, y);
            if (c != 0)
            {
                return Math.Sign(c);
            }
        }

        return Prerelease.Length.CompareTo(other.Prerelease.Length);
    }

    public bool Equals(SemVer? other) => other is not null && CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is SemVer v && Equals(v);

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, string.Join('.', Prerelease));

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(Major.ToString(CultureInfo.InvariantCulture)).Append('.').Append(Minor.ToString(CultureInfo.InvariantCulture)).Append('.').Append(Patch.ToString(CultureInfo.InvariantCulture));
        if (Prerelease.Length > 0)
        {
            sb.Append('-').AppendJoin('.', Prerelease);
        }

        return sb.ToString();
    }
}

/// <summary>
/// An npm version range (the <c>node-semver</c> grammar documented with npm: comparators, hyphen ranges, x-ranges, tilde, caret, <c>||</c>).
/// A prerelease version satisfies a comparator set only when a comparator of that set names a prerelease of the same major.minor.patch.
/// </summary>
internal sealed class SemVerRange
{
    private readonly List<List<Comparator>> _sets;

    private SemVerRange(List<List<Comparator>> sets) => _sets = sets;

    private readonly record struct Comparator(string Op, SemVer Version);

    /// <summary>Parses a range; returns false for text that is not a valid range (a dist-tag, a URL, ...).</summary>
    public static bool TryParse(string? text, out SemVerRange range)
    {
        range = null!;
        if (text is null || text.Length > 1024)
        {
            return false;
        }

        var sets = new List<List<Comparator>>();
        foreach (string part in text.Split("||"))
        {
            if (!TryParseSet(part.Trim(), out List<Comparator>? set))
            {
                return false;
            }

            sets.Add(set);
        }

        range = new SemVerRange(sets);
        return true;
    }

    /// <summary>True when <paramref name="v"/> satisfies the range.</summary>
    public bool Satisfies(SemVer v)
    {
        foreach (List<Comparator> set in _sets)
        {
            if (SetSatisfies(set, v))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The highest satisfying version, or null.</summary>
    public SemVer? MaxSatisfying(IEnumerable<SemVer> versions)
    {
        SemVer? best = null;
        foreach (SemVer v in versions)
        {
            if (Satisfies(v) && (best is null || v.CompareTo(best) > 0))
            {
                best = v;
            }
        }

        return best;
    }

    private static bool SetSatisfies(List<Comparator> set, SemVer v)
    {
        foreach (Comparator c in set)
        {
            int cmp = v.CompareTo(c.Version);
            bool ok = c.Op switch
            {
                "<" => cmp < 0,
                "<=" => cmp <= 0,
                ">" => cmp > 0,
                ">=" => cmp >= 0,
                _ => cmp == 0,
            };
            if (!ok)
            {
                return false;
            }
        }

        if (!v.IsPrerelease)
        {
            return true;
        }

        foreach (Comparator c in set)
        {
            if (c.Version.IsPrerelease && c.Version.Major == v.Major && c.Version.Minor == v.Minor && c.Version.Patch == v.Patch)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A partial version: wildcard components are -1.</summary>
    private readonly record struct Partial(long Major, long Minor, long Patch, string[] Pre)
    {
        public bool IsAny => Major < 0;
    }

    private static bool TryPartial(string s, out Partial p)
    {
        p = default;
        s = s.Trim();
        if (s.Length > 0 && (s[0] == 'v' || s[0] == 'V' || s[0] == '='))
        {
            s = s[1..];
        }

        int plus = s.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            s = s[..plus];
        }

        string[] pre = [];
        int dash = s.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            pre = s[(dash + 1)..].Split('.');
            s = s[..dash];
        }

        if (s.Length == 0)
        {
            p = new Partial(-1, -1, -1, []);
            return true;
        }

        string[] parts = s.Split('.');
        if (parts.Length > 3)
        {
            return false;
        }

        var nums = new long[3] { -1, -1, -1 };
        for (int i = 0; i < parts.Length; i++)
        {
            string x = parts[i];
            if (x is "x" or "X" or "*")
            {
                break; // everything after a wildcard is a wildcard
            }

            if (!SemVer.TryNumber(x, out nums[i]))
            {
                return false;
            }
        }

        if (nums[0] < 0)
        {
            nums[1] = nums[2] = -1;
        }
        else if (nums[1] < 0)
        {
            nums[2] = -1;
        }

        p = new Partial(nums[0], nums[1], nums[2], nums[2] >= 0 ? pre : []);
        return true;
    }

    private static SemVer V(long a, long b, long c, string[]? pre = null) => new(a, b, c, pre);

    // The upper bound "<X.Y.Z-0" excludes prereleases of the next version, as the npm docs describe for caret and tilde ranges.
    private static SemVer Below(long a, long b, long c) => V(a, b, c, ["0"]);

    private static bool TryParseSet(string text, out List<Comparator> set)
    {
        set = [];
        if (text.Length == 0)
        {
            set.Add(new Comparator(">=", V(0, 0, 0)));
            return true;
        }

        // Hyphen range: "A - B" (spaces required around the hyphen).
        int hy = text.IndexOf(" - ", StringComparison.Ordinal);
        if (hy >= 0)
        {
            if (!TryPartial(text[..hy], out Partial lo) || !TryPartial(text[(hy + 3)..], out Partial hi))
            {
                return false;
            }

            if (!lo.IsAny)
            {
                set.Add(new Comparator(">=", V(lo.Major, Math.Max(lo.Minor, 0), Math.Max(lo.Patch, 0), lo.Pre)));
            }

            if (!hi.IsAny)
            {
                if (hi.Minor < 0)
                {
                    set.Add(new Comparator("<", Below(hi.Major + 1, 0, 0)));
                }
                else if (hi.Patch < 0)
                {
                    set.Add(new Comparator("<", Below(hi.Major, hi.Minor + 1, 0)));
                }
                else
                {
                    set.Add(new Comparator("<=", V(hi.Major, hi.Minor, hi.Patch, hi.Pre)));
                }
            }

            if (set.Count == 0)
            {
                set.Add(new Comparator(">=", V(0, 0, 0)));
            }

            return true;
        }

        // Normalise "> 1.2.3" (operator, space, version) into one token.
        string[] raw = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var tokens = new List<string>();
        for (int i = 0; i < raw.Length; i++)
        {
            string t = raw[i];
            if (IsBareOperator(t) && i + 1 < raw.Length)
            {
                t += raw[++i];
            }

            tokens.Add(t);
        }

        foreach (string token in tokens)
        {
            if (!TryParseToken(token, set))
            {
                return false;
            }
        }

        if (set.Count == 0)
        {
            set.Add(new Comparator(">=", V(0, 0, 0)));
        }

        return true;
    }

    private static bool IsBareOperator(string t) => t is "<" or "<=" or ">" or ">=" or "=" or "^" or "~" or "~>";

    private static bool TryParseToken(string token, List<Comparator> set)
    {
        string op = "";
        string rest = token;
        foreach (string candidate in new[] { "<=", ">=", "~>", "<", ">", "=", "^", "~" })
        {
            if (token.StartsWith(candidate, StringComparison.Ordinal))
            {
                op = candidate;
                rest = token[candidate.Length..];
                break;
            }
        }

        if (!TryPartial(rest, out Partial p))
        {
            return false;
        }

        if (p.IsAny)
        {
            // "*", "x" and the empty version match every non-prerelease version; "<*" and ">*" match nothing useful and are treated as "any".
            set.Add(new Comparator(">=", V(0, 0, 0)));
            return true;
        }

        long mi = Math.Max(p.Minor, 0), pa = Math.Max(p.Patch, 0);
        switch (op)
        {
            case "^":
                set.Add(new Comparator(">=", V(p.Major, mi, pa, p.Pre)));
                if (p.Major > 0 || p.Minor < 0)
                {
                    set.Add(new Comparator("<", Below(p.Major + 1, 0, 0)));
                }
                else if (p.Minor > 0 || p.Patch < 0)
                {
                    set.Add(new Comparator("<", Below(0, p.Minor + 1, 0)));
                }
                else
                {
                    set.Add(new Comparator("<", Below(0, 0, p.Patch + 1)));
                }

                return true;
            case "~":
            case "~>":
                set.Add(new Comparator(">=", V(p.Major, mi, pa, p.Pre)));
                set.Add(new Comparator("<", p.Minor < 0 ? Below(p.Major + 1, 0, 0) : Below(p.Major, p.Minor + 1, 0)));
                return true;
            case "<":
                set.Add(new Comparator("<", V(p.Major, mi, pa, p.Pre)));
                return true;
            case "<=":
                if (p.Minor < 0)
                {
                    set.Add(new Comparator("<", Below(p.Major + 1, 0, 0)));
                }
                else if (p.Patch < 0)
                {
                    set.Add(new Comparator("<", Below(p.Major, p.Minor + 1, 0)));
                }
                else
                {
                    set.Add(new Comparator("<=", V(p.Major, p.Minor, p.Patch, p.Pre)));
                }

                return true;
            case ">":
                if (p.Minor < 0)
                {
                    set.Add(new Comparator(">=", V(p.Major + 1, 0, 0)));
                }
                else if (p.Patch < 0)
                {
                    set.Add(new Comparator(">=", V(p.Major, p.Minor + 1, 0)));
                }
                else
                {
                    set.Add(new Comparator(">", V(p.Major, p.Minor, p.Patch, p.Pre)));
                }

                return true;
            case ">=":
                set.Add(new Comparator(">=", V(p.Major, mi, pa, p.Pre)));
                return true;
            default: // "" or "=": an exact version or an x-range
                if (p.Minor < 0)
                {
                    set.Add(new Comparator(">=", V(p.Major, 0, 0)));
                    set.Add(new Comparator("<", Below(p.Major + 1, 0, 0)));
                }
                else if (p.Patch < 0)
                {
                    set.Add(new Comparator(">=", V(p.Major, p.Minor, 0)));
                    set.Add(new Comparator("<", Below(p.Major, p.Minor + 1, 0)));
                }
                else
                {
                    set.Add(new Comparator("=", V(p.Major, p.Minor, p.Patch, p.Pre)));
                }

                return true;
        }
    }
}
