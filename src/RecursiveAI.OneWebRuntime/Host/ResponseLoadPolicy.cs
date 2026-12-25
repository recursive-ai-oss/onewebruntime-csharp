using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Csp;
using RecursiveAI.OneWebRuntime.Fetch;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// What the headers of a response allow of the loads made for the top-level document it will become, before that document exists: a host
/// that reads ahead in an HTML response while it arrives asks here, by the rules <c>ScriptingContext.CheckLoad</c> applies once the
/// document is there (Upgrade Insecure Requests, Mixed Content, Content Security Policy and Referrer Policy). Policies in the markup are
/// not known here, so a host stops reading ahead where one appears. Not for frames or for documents that inherit their creator's policies.
/// Nothing is reported. It may be called from any thread.
/// </summary>
public sealed class ResponseLoadPolicy
{
    private readonly Uri _document;
    private readonly CspList _csp = new();
    private readonly bool _upgrades;
    private readonly bool _secure;

    /// <summary>The policies of a response.</summary>
    /// <param name="documentUrl">The address the document will have: that of the response, after redirects.</param>
    /// <param name="headers">The response headers.</param>
    public ResponseLoadPolicy(Uri documentUrl, IEnumerable<KeyValuePair<string, string>> headers)
    {
        ArgumentNullException.ThrowIfNull(documentUrl);
        ArgumentNullException.ThrowIfNull(headers);
        _document = documentUrl;
        ReferrerPolicy = Referrers.Header(Cors.Header(headers, "Referrer-Policy")) ?? string.Empty;
        foreach (KeyValuePair<string, string> header in headers)
        {
            bool enforced = header.Key.Equals("Content-Security-Policy", StringComparison.OrdinalIgnoreCase);
            if (enforced || header.Key.Equals("Content-Security-Policy-Report-Only", StringComparison.OrdinalIgnoreCase))
            {
                _csp.Add(header.Value, !enforced, documentUrl);
            }
        }

        _upgrades = _csp.Enforces("upgrade-insecure-requests");
        _secure = documentUrl.Scheme == "https";
        // Sandboxed without allow-same-origin the document has an opaque origin, which 'self' does not match (HTML, "sandboxed origin
        // browsing context flag").
        string origin = (_csp.Sandbox & Navigation.SandboxFlags.Origin) != 0 ? "null" : WebContext.OriginOf(documentUrl);
        FeaturePolicy = Navigation.DocumentFeaturePolicy.Empty(origin).WithHeaders(headers);
    }

    /// <summary>The referrer policy of the response, empty when it names none.</summary>
    public string ReferrerPolicy { get; }

    /// <summary>The Permissions Policy the document will start with, which a host needs for the requests it delegates features to.</summary>
    public Navigation.DocumentFeaturePolicy FeaturePolicy { get; }

    /// <summary>Whether a <c>sandbox</c> directive restricts the document, which may then have another origin than its address.</summary>
    public bool IsSandboxed => _csp.Sandbox != Navigation.SandboxFlags.None;

    /// <summary>As <c>ScriptingContext.CheckLoad</c>. <see cref="LoadCheck.ByAddress"/> has no elements to look at here.</summary>
    /// <param name="load">The load.</param>
    /// <returns>The URL to fetch and the referrer to send, or a refusal.</returns>
    public LoadDecision CheckLoad(LoadCheck load)
    {
        ArgumentNullException.ThrowIfNull(load);
        Uri? url = Hosting.ScriptingContext.Secured(load.Url, load.Kind, load.FromImageSet, _upgrades, _secure);
        if (url is null)
        {
            return default;
        }

        if (!_csp.IsEmpty && PolicyResolver.Directives(load.Kind) is { } directives
            && !_csp.AllowsUrl(directives, url, load.Nonce, load.ParserInserted, load.Integrity, load.RedirectedFrom is not null, load.RedirectedFrom, report: false))
        {
            return default;
        }

        return new LoadDecision(url, Referrers.Determine(_document, url, Referrers.Meta(load.ReferrerPolicy) ?? ReferrerPolicy));
    }

    /// <summary>Whether the policy's <c>base-uri</c> lets a <c>base</c> element set this address.</summary>
    /// <param name="url">The absolute address.</param>
    public bool AllowsBaseUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return _csp.IsEmpty || _csp.AllowsUrl(Destinations.BaseUri, url, report: false);
    }
}
