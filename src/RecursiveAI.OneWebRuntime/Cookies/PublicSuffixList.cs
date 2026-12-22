using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Cookies;

/// <summary>
/// The Public Suffix List (https://publicsuffix.org/): which host names are registry-controlled suffixes, and so what a site's registrable domain is.
/// Cookies use it to refuse a <c>Domain</c> attribute that would span unrelated sites (RFC 6265bis §5.5 storage model, step 11) and to decide whether two
/// hosts are the same site. The data is an embedded snapshot, read the first time a host is looked up, so an app that never sets a cookie never reads it.
/// </summary>
public static class PublicSuffixList
{
    private static readonly Lazy<(HashSet<string> Rules, HashSet<string> Wildcards, HashSet<string> Exceptions)> s_data = new(Load);

    private static (HashSet<string>, HashSet<string>, HashSet<string>) Load()
    {
        var rules = new HashSet<string>(StringComparer.Ordinal);
        var wildcards = new HashSet<string>(StringComparer.Ordinal);
        var exceptions = new HashSet<string>(StringComparer.Ordinal);
        using Stream? raw = typeof(PublicSuffixList).Assembly.GetManifestResourceStream("RecursiveAI.OneWebRuntime.Data.public-suffix-list.bin");
        if (raw is null)
        {
            return (rules, wildcards, exceptions);
        }

        using var gzip = new GZipStream(raw, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, System.Text.Encoding.ASCII);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0)
            {
                continue;
            }

            if (line[0] == '!')
            {
                exceptions.Add(line[1..]);
            }
            else if (line.StartsWith("*.", StringComparison.Ordinal))
            {
                wildcards.Add(line[2..]);
            }
            else
            {
                rules.Add(line);
            }
        }

        return (rules, wildcards, exceptions);
    }

    /// <summary>
    /// The length in labels of the public suffix of a host (its labels, left to right) by the list's algorithm (an unlisted top-level label is a suffix of one label;
    /// an exception rule wins; otherwise the longest matching rule).
    /// </summary>
    private static int SuffixLabels(string[] labels)
    {
        (HashSet<string> rules, HashSet<string> wildcards, HashSet<string> exceptions) = s_data.Value;
        int best = 1;
        for (int i = 0; i < labels.Length; i++)
        {
            string tail = string.Join('.', labels, i, labels.Length - i);
            int count = labels.Length - i;
            if (exceptions.Contains(tail))
            {
                return count - 1;
            }

            if (rules.Contains(tail))
            {
                best = Math.Max(best, count);
            }

            // A wildcard rule "*.x" matches one more label than "x" has: the tail "a.x" is a suffix when "x" is a wildcard base.
            int dot = tail.IndexOf('.', StringComparison.Ordinal);
            if (dot >= 0 && wildcards.Contains(tail[(dot + 1)..]))
            {
                best = Math.Max(best, count);
            }
        }

        return best;
    }

    /// <summary>Whether <paramref name="host"/> (lower-case, ASCII, no trailing dot) is a public suffix, such as <c>com</c> or <c>co.uk</c>.</summary>
    /// <param name="host">The host name.</param>
    public static bool IsPublicSuffix(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.Length == 0)
        {
            return false;
        }

        string[] labels = host.Split('.');
        return SuffixLabels(labels) >= labels.Length;
    }

    /// <summary>
    /// The registrable domain of <paramref name="host"/> (the public suffix and one label before it, <c>example.co.uk</c> for <c>www.example.co.uk</c>),
    /// or <see langword="null"/> when the host is itself a public suffix or has no suffix.
    /// </summary>
    /// <param name="host">The host name, lower-case ASCII (the form <see cref="Uri.IdnHost"/> gives).</param>
    public static string? GetRegistrableDomain(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        string[] labels = host.Split('.');
        int suffix = SuffixLabels(labels);
        if (labels.Length <= suffix)
        {
            return null;
        }

        return string.Join('.', labels, labels.Length - suffix - 1, suffix + 1);
    }
}
