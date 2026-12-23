using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Navigation;

namespace RecursiveAI.OneWebRuntime.Csp;

/// <summary>What a piece of inline code or style is, for the directives that govern it.</summary>
internal enum InlineKind
{
    Script,
    ScriptAttribute,
    ScriptNavigation,
    Style,
}

/// <summary>One serialized policy (Content Security Policy Level 3 §2.2): its directives, where "self" is and whether it only reports.</summary>
internal sealed class CspPolicy
{
    private readonly Dictionary<string, string[]> _directives = new(StringComparer.Ordinal);

    private CspPolicy(string text, bool reportOnly, bool fromMeta, Uri self)
    {
        Text = text;
        ReportOnly = reportOnly;
        FromMeta = fromMeta;
        Self = self;
        foreach (string part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] tokens = part.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
            {
                continue;
            }

            string name = tokens[0].ToLowerInvariant();
            // A meta element cannot deliver these.
            if (!fromMeta || name is not ("report-uri" or "frame-ancestors" or "sandbox"))
            {
                _directives.TryAdd(name, tokens[1..]);
            }
        }
    }

    internal string Text { get; }

    internal bool ReportOnly { get; }

    internal bool FromMeta { get; }

    /// <summary>The URL of the resource the policy came with.</summary>
    internal Uri Self { get; }

    internal static CspPolicy? Parse(string text, bool reportOnly, bool fromMeta, Uri self)
    {
        var policy = new CspPolicy(text.Trim(), reportOnly, fromMeta, self);
        return policy._directives.Count == 0 ? null : policy;
    }

    internal string[]? Directive(string name) => _directives.GetValueOrDefault(name);

    /// <summary>The first directive of the fallback list the policy has, or null.</summary>
    internal (string Name, string[] Sources)? Effective(ReadOnlySpan<string> fallback)
    {
        foreach (string name in fallback)
        {
            if (_directives.TryGetValue(name, out string[]? sources))
            {
                return (name, sources);
            }
        }

        return null;
    }
}

/// <summary>A resource or a piece of code a policy refused (or, report-only, would have).</summary>
internal sealed record CspViolation(CspPolicy Policy, string Directive, string EffectiveDirective, string Blocked, string Sample)
{
    /// <summary>The element whose inline code or style it was; null otherwise.</summary>
    internal MutableNode Element { get; init; }
}

/// <summary>
/// The policies of a document or worker (its "CSP list"). Every enforced policy has to allow what is asked; a report-only one only raises
/// <see cref="Violated"/>.
/// </summary>
internal sealed class CspList
{
    private const int MaxPolicies = 64;

    // Replaced, never changed: loads are checked off the event-loop thread while a meta element may add a policy.
    private CspPolicy[] _policies = [];

    internal Action<CspViolation>? Violated { get; set; }

    internal IReadOnlyList<CspPolicy> Policies => _policies;

    internal bool IsEmpty => _policies.Length == 0;

    /// <summary>Whether an enforced policy has the directive.</summary>
    internal bool Enforces(string directive) => _policies.Any(p => !p.ReportOnly && p.Directive(directive) is not null);

    /// <summary>The restrictions the <c>sandbox</c> directives of the enforced policies put on a document.</summary>
    internal SandboxFlags Sandbox => _policies.Where(p => !p.ReportOnly).Aggregate(
        SandboxFlags.None, (flags, p) => p.Directive("sandbox") is { } tokens ? flags | Sandboxing.Parse(string.Join(' ', tokens)) : flags);

    /// <summary>
    /// <c>frame-ancestors</c>: whether the resource at <paramref name="url"/> may be framed by pages of all these origins.
    /// </summary>
    internal bool AllowsAncestors(IReadOnlyList<string> origins, Uri url)
    {
        bool allowed = true;
        foreach (CspPolicy policy in _policies)
        {
            if (policy.Directive("frame-ancestors") is { } sources
                && !origins.All(o => Uri.TryCreate(o, UriKind.Absolute, out Uri? ancestor) && sources.Any(s => SourceMatches(s, ancestor, policy.Self, redirected: false))))
            {
                allowed &= Refuse(policy, "frame-ancestors", "frame-ancestors", CspReports.Strip(url), string.Empty);
            }
        }

        return allowed;
    }

    /// <summary>Adds the policies of a header value, which separates them with commas.</summary>
    internal void Add(string value, bool reportOnly, Uri self, bool fromMeta = false)
    {
        foreach (string text in fromMeta ? [value] : value.Split(','))
        {
            if (_policies.Length < MaxPolicies && CspPolicy.Parse(text, reportOnly, fromMeta, self) is { } policy)
            {
                _policies = [.. _policies, policy];
            }
        }
    }

    internal void CopyFrom(CspList other) => _policies = [.. _policies, .. other._policies];

    /// <summary>A request for <paramref name="url"/> whose destination the fallback list governs.</summary>
    internal bool AllowsUrl(string[] fallback, Uri url, string? nonce = null, bool parserInserted = false, string? integrity = null, bool redirected = false, Uri? requested = null, bool report = true)
    {
        bool allowed = true;
        foreach (CspPolicy policy in _policies)
        {
            if (policy.Effective(fallback) is not var (name, sources) || UrlMatches(policy, fallback[0], sources, url, nonce, parserInserted, integrity, redirected))
            {
                continue;
            }

            // A report names what was asked for, not where redirects led.
            allowed &= report ? Refuse(policy, name, fallback[0], CspReports.Strip(requested ?? url), string.Empty) : policy.ReportOnly;
        }

        return allowed;
    }

    /// <summary>Inline script or style, an event handler or <c>style</c> attribute, or a <c>javascript:</c> URL.</summary>
    internal bool AllowsInline(InlineKind kind, string source, string? nonce = null, MutableNode element = default, bool parserInserted = true)
    {
        bool allowed = true;
        string[] fallback = kind switch
        {
            InlineKind.Script or InlineKind.ScriptNavigation => Destinations.ScriptElement,
            InlineKind.ScriptAttribute => Destinations.ScriptAttribute,
            _ => Destinations.StyleElement,
        };
        foreach (CspPolicy policy in _policies)
        {
            if (policy.Effective(fallback) is not var (name, sources))
            {
                continue;
            }

            bool script = kind != InlineKind.Style;
            bool hashOrNonce = sources.Any(s => IsNonce(s) || IsHash(s)) || (script && Has(sources, "'strict-dynamic'"));
            bool own = kind is InlineKind.Script or InlineKind.Style;
            if ((!hashOrNonce && Has(sources, "'unsafe-inline'"))
                || (own && NonceMatches(sources, nonce))
                // 'strict-dynamic': a script element that a trusted script made, not the parser, runs too.
                || (kind == InlineKind.Script && !parserInserted && Has(sources, "'strict-dynamic'"))
                || ((own || Has(sources, "'unsafe-hashes'")) && HashMatches(sources, source)))
            {
                continue;
            }

            allowed &= Refuse(policy, name, fallback[0], "inline", Has(sources, "'report-sample'") ? source[..Math.Min(source.Length, 40)] : string.Empty, element);
        }

        return allowed;
    }

    /// <summary>Whether strings may be compiled: <c>eval</c>, <c>new Function</c> and string timers.</summary>
    internal bool AllowsEval(string source)
    {
        bool allowed = true;
        foreach (CspPolicy policy in _policies)
        {
            if (policy.Effective(["script-src", "default-src"]) is var (name, sources) && !Has(sources, "'unsafe-eval'"))
            {
                allowed &= Refuse(policy, name, "script-src", "eval", Has(sources, "'report-sample'") ? source[..Math.Min(source.Length, 40)] : string.Empty);
            }
        }

        return allowed;
    }

    // Reports the violation; true when the policy lets it happen anyway.
    private bool Refuse(CspPolicy policy, string directive, string effective, string blocked, string sample, MutableNode element = default)
    {
        Violated?.Invoke(new CspViolation(policy, directive, effective, blocked, sample) { Element = element });
        return policy.ReportOnly;
    }

    private static bool UrlMatches(CspPolicy policy, string destination, string[] sources, Uri url, string? nonce, bool parserInserted, string? integrity, bool redirected)
    {
        if (destination is "script-src-elem" or "worker-src")
        {
            if (NonceMatches(sources, nonce) || IntegrityListed(sources, integrity))
            {
                return true;
            }

            // 'strict-dynamic': lists of addresses are ignored, and trust passes to the scripts a trusted script adds.
            if (Has(sources, "'strict-dynamic'"))
            {
                return !parserInserted;
            }
        }
        else if (destination == "style-src-elem" && NonceMatches(sources, nonce))
        {
            return true;
        }

        return sources.Any(s => SourceMatches(s, url, policy.Self, redirected));
    }

    private static bool Has(string[] sources, string keyword) => sources.Contains(keyword, StringComparer.OrdinalIgnoreCase);

    private static bool IsNonce(string source) => source.Length > 8 && source.StartsWith("'nonce-", StringComparison.OrdinalIgnoreCase) && source[^1] == '\'';

    private static bool IsHash(string source) => source.Length > 9 && source[^1] == '\''
        && (source.StartsWith("'sha256-", StringComparison.OrdinalIgnoreCase) || source.StartsWith("'sha384-", StringComparison.OrdinalIgnoreCase)
            || source.StartsWith("'sha512-", StringComparison.OrdinalIgnoreCase));

    private static bool NonceMatches(string[] sources, string? nonce) =>
        !string.IsNullOrEmpty(nonce) && sources.Any(s => IsNonce(s) && s.AsSpan(7, s.Length - 8).SequenceEqual(nonce));

    private static bool HashMatches(string[] sources, string source)
    {
        byte[]? bytes = null;
        foreach (string s in sources)
        {
            if (!IsHash(s))
            {
                continue;
            }

            bytes ??= System.Text.Encoding.UTF8.GetBytes(source);
            byte[] digest = s[4] switch { '2' => SHA256.HashData(bytes), '3' => SHA384.HashData(bytes), _ => SHA512.HashData(bytes) };
            if (Digest(s[8..^1]) == Convert.ToBase64String(digest))
            {
                return true;
            }
        }

        return false;
    }

    // base64url is accepted for base64.
    private static string Digest(string value) => value.Replace('-', '+').Replace('_', '/');

    // Every hash the element's integrity attribute pins is one the policy lists.
    private static bool IntegrityListed(string[] sources, string? integrity)
    {
        string[] pinned = integrity?.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries) ?? [];
        return pinned.Length > 0 && pinned.All(p =>
        {
            int dash = p.IndexOf('-', StringComparison.Ordinal);
            return dash > 0 && sources.Any(s => IsHash(s) && s.AsSpan(1, 6).Equals(p.AsSpan(0, dash), StringComparison.OrdinalIgnoreCase)
                && Digest(s[8..^1]) == Digest(p[(dash + 1)..].Split('?')[0]));
        });
    }

    /// <summary>"Does url match expression" (§6.7.2.8).</summary>
    internal static bool SourceMatches(string expression, Uri url, Uri self, bool redirected)
    {
        if (expression == "*")
        {
            return url.Scheme is "http" or "https" or "ws" or "wss" || url.Scheme == self.Scheme;
        }

        if (expression.StartsWith('\''))
        {
            return expression.Equals("'self'", StringComparison.OrdinalIgnoreCase) && IsSelf(url, self);
        }

        if (expression.EndsWith(':') && expression.IndexOf('/', StringComparison.Ordinal) < 0)
        {
            return SchemeMatches(expression[..^1], url.Scheme);
        }

        // host-source: [scheme://] host [:port] [/path]
        string rest = expression;
        string? scheme = null;
        int slashes = rest.IndexOf("://", StringComparison.Ordinal);
        if (slashes >= 0)
        {
            scheme = rest[..slashes];
            rest = rest[(slashes + 3)..];
        }

        int slash = rest.IndexOf('/', StringComparison.Ordinal);
        string path = slash < 0 ? string.Empty : rest[slash..];
        rest = slash < 0 ? rest : rest[..slash];
        int colon = rest.LastIndexOf(':');
        if (colon >= 0 && rest.IndexOf(']', colon) >= 0)
        {
            colon = -1;
        }

        string? port = colon < 0 ? null : rest[(colon + 1)..];
        string host = colon < 0 ? rest : rest[..colon];
        if (host.Length == 0 || url.Host.Length == 0 || !SchemeMatches(scheme ?? self.Scheme, url.Scheme))
        {
            return false;
        }

        bool hostMatches = host == "*"
            || (host.StartsWith("*.", StringComparison.Ordinal) ? url.Host.EndsWith(host[1..], StringComparison.OrdinalIgnoreCase) : url.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
        bool portMatches = port switch
        {
            null => url.IsDefaultPort,
            "*" => true,
            // An insecure source also allows the secure default port.
            _ => int.TryParse(port, out int number) && (number == url.Port || (number == 80 && url.Port == 443)),
        };
        if (!hostMatches || !portMatches)
        {
            return false;
        }

        if (path.Length == 0 || redirected)
        {
            return true;
        }

        string expected = Uri.UnescapeDataString(path);
        string actual = Uri.UnescapeDataString(url.AbsolutePath);
        return expected.EndsWith('/') ? actual.StartsWith(expected, StringComparison.Ordinal) : actual == expected;
    }

    private static bool SchemeMatches(string source, string url) => source.ToLowerInvariant() switch
    {
        var s when s == url => true,
        "http" => url == "https",
        "ws" => url is "wss" or "http" or "https",
        "wss" => url == "https",
        _ => false,
    };

    // The same origin, or the same host over a connection at least as secure on default ports.
    private static bool IsSelf(Uri url, Uri self)
    {
        if (self.Scheme is not ("http" or "https") || !url.Host.Equals(self.Host, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        bool samePort = url.Port == self.Port || (url.IsDefaultPort && self.IsDefaultPort);
        return samePort && (url.Scheme == self.Scheme || url.Scheme is "https" or "wss" || (self.Scheme == "http" && url.Scheme == "ws"));
    }
}

/// <summary>The directive fallback lists of §6.8, the first name being the effective directive.</summary>
internal static class Destinations
{
    internal static readonly string[] ScriptElement = ["script-src-elem", "script-src", "default-src"];
    internal static readonly string[] ScriptAttribute = ["script-src-attr", "script-src", "default-src"];
    internal static readonly string[] StyleElement = ["style-src-elem", "style-src", "default-src"];
    internal static readonly string[] Image = ["img-src", "default-src"];
    internal static readonly string[] Font = ["font-src", "default-src"];
    internal static readonly string[] Media = ["media-src", "default-src"];
    internal static readonly string[] Frame = ["frame-src", "child-src", "default-src"];
    internal static readonly string[] FormAction = ["form-action"];
    internal static readonly string[] BaseUri = ["base-uri"];
    internal static readonly string[] Connect = ["connect-src", "default-src"];
    internal static readonly string[] Worker = ["worker-src", "child-src", "script-src", "default-src"];
}
