using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Csp;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Hosting;

// The document's policy container (HTML §7.1.5): what its response and its markup say about its own loads.
public sealed partial class ScriptingContext
{
    /// <summary>The document's referrer policy; empty for the default.</summary>
    internal string ReferrerPolicy { get; private set; } = string.Empty;

    private CspList? _csp;
    private bool _secureCreator;
    private int _hostEvaluations;

    /// <summary>The document's Content Security Policy list.</summary>
    internal CspList Csp => _csp ??= new CspList { Violated = ReportViolation };

    // Past this many a document says nothing more: a violation handler that violates the policy would otherwise never stop.
    private const int MaxViolations = 1000;

    private int _violations;
    private IReadOnlyDictionary<string, Uri>? _reportingEndpoints;
    private bool _upgradingCreator;

    /// <summary>The status of the response the document came from; 0 where there was none.</summary>
    internal int ResponseStatus { get; set; }

    // Called on whatever thread the check ran on.
    private void ReportViolation(CspViolation violation)
    {
        if (Interlocked.Increment(ref _violations) > MaxViolations)
        {
            return;
        }

        Console.Warn((violation.Policy.ReportOnly ? "Report only: " : string.Empty) + "Content Security Policy blocked " + violation.Blocked + " by the directive " + violation.Directive + ".");
        Loop.QueueTask(TaskSource.DomManipulation, () => DispatchViolation(violation));
    }

    // CSP §5.3: the event on the element or the document (the global in a worker), then the reports.
    private void DispatchViolation(CspViolation violation)
    {
        var source = new CspReportSource(
            DocumentUrl, OriginString, Uri.TryCreate(DocumentObject?.Referrer, UriKind.Absolute, out Uri? referrer) ? CspReports.Strip(referrer) : string.Empty,
            ResponseStatus, _reportingEndpoints);
        var violated = new SecurityPolicyViolationEvent("securitypolicyviolation", new SecurityPolicyViolationEventInit
        {
            Bubbles = true,
            Composed = true,
            DocumentURI = CspReports.Strip(source.Document),
            Referrer = source.Referrer,
            BlockedURI = violation.Blocked,
            EffectiveDirective = violation.EffectiveDirective,
            ViolatedDirective = violation.EffectiveDirective,
            OriginalPolicy = violation.Policy.Text,
            Sample = violation.Sample,
            Disposition = violation.Policy.ReportOnly ? SecurityPolicyViolationEventDisposition.Report : SecurityPolicyViolationEventDisposition.Enforce,
            StatusCode = (ushort)Math.Clamp(source.Status, 0, ushort.MaxValue),
        });
        global::RecursiveAI.OneWebRuntime.Dom.EventTarget target = _workerGlobal is null ? WindowObject : _workerGlobal;
        if (Dom is not null)
        {
            target = !violation.Element.IsNull && violation.Element.IsConnected && Dom.Wrap(violation.Element) is { } element ? element : Dom.DocumentObject;
        }

        target.DispatchEventReportingErrors(violated.Trust(), Loop);
        CspReports.Send(ReportingResolver, violation, source, ProhibitsMixedContent, UpgradesInsecureRequests);
    }

    // Under the document's policies, which do not apply to its reports.
    private IResourceResolver ReportingResolver => ((PolicyResolver)Environment.Resolver!).Inner;

    // Code a host runs (an isolated world, an evaluation) may compile strings whatever the page's policy says, as may what it calls
    // while it runs.
    internal HostEvaluation EvaluatingForHost() => new(this);

    internal readonly struct HostEvaluation : IDisposable
    {
        private readonly ScriptingContext _context;

        internal HostEvaluation(ScriptingContext context)
        {
            _context = context;
            context._hostEvaluations++;
        }

        public void Dispose() => _context._hostEvaluations--;
    }

    internal bool HidesNonces => _csp?.Policies.Any(p => !p.FromMeta) == true;

    // The error document of a navigation that was refused: nobody's origin.
    internal void MakeOpaque() => ApplySandbox(Navigation.SandboxFlags.Origin);

    // Upgrade Insecure Requests: a document's own policy, or that of a page around it.
    internal bool UpgradesInsecureRequests => _upgradingCreator || _csp?.Enforces("upgrade-insecure-requests") == true
        || (Navigable?.Parent?.ActiveContext.UpgradesInsecureRequests ?? false);

    private (string Url, bool Allowed) _base;

    // base-uri: whether a base element may set this address. The answer is kept while the address stays the same.
    internal bool AllowsBase(string url)
    {
        if (_csp is not { IsEmpty: false })
        {
            return true;
        }

        if (_base.Url != url)
        {
            _base = (url, !Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) || _csp.AllowsUrl(Destinations.BaseUri, parsed));
        }

        return _base.Allowed;
    }

    /// <summary>
    /// Judges a load a host is about to make for this document by itself, by the rules the document's own loads are held to: Upgrade Insecure
    /// Requests, Mixed Content, Content Security Policy and Referrer Policy. Ask before the first request and again for every redirect
    /// (<see cref="LoadCheck.RedirectedFrom"/>). It may be called from any thread unless <see cref="LoadCheck.ByAddress"/> is set.
    /// </summary>
    /// <param name="load">The load.</param>
    /// <returns>The URL to fetch and the referrer to send, or a refusal.</returns>
    public LoadDecision CheckLoad(LoadCheck load)
    {
        ArgumentNullException.ThrowIfNull(load);
        string? nonce = load.Nonce;
        string? referrerPolicy = load.ReferrerPolicy;
        if (load.ByAddress)
        {
            FromElement(load.RedirectedFrom ?? load.Url, ref nonce, ref referrerPolicy);
        }

        Uri? url = Secured(load.Url, load.Kind, load.FromImageSet);
        if (url is null)
        {
            return default;
        }

        if (_csp is { IsEmpty: false } policies && PolicyResolver.Directives(load.Kind) is { } directives
            && !policies.AllowsUrl(directives, url, nonce, load.ParserInserted, load.Integrity, load.RedirectedFrom is not null, load.RedirectedFrom, load.Report))
        {
            return default;
        }

        return new LoadDecision(url, Referrers.Determine(DocumentUrl, url, Referrers.Meta(referrerPolicy) ?? ReferrerPolicy));
    }

    /// <summary>Whether the policy's <c>base-uri</c> lets a <c>base</c> element set this address; nothing is reported.</summary>
    /// <param name="url">The absolute address.</param>
    public bool AllowsBaseUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return _csp is not { IsEmpty: false } policies || policies.AllowsUrl(Destinations.BaseUri, url, report: false);
    }

    /// <summary>
    /// The text of a style sheet a host read for this document: by its byte order mark, then the charset of its <c>Content-Type</c>, its
    /// <c>@charset</c> rule and else the document's encoding. For a sheet the document has loaded itself, the encoding it was read with then.
    /// The document's thread only.
    /// </summary>
    /// <param name="url">The address the sheet was asked for by, before any upgrade or redirect.</param>
    /// <param name="bytes">The body as received.</param>
    /// <param name="contentType">The response's <c>Content-Type</c>, or null.</param>
    public string DecodeStyleSheet(Uri url, ReadOnlyMemory<byte> bytes, string? contentType)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (Dom?.Styles.SheetEncoding(url.GetLeftPart(UriPartial.Query)) is { } known)
        {
            contentType = "text/css; charset=" + known;
        }

        return DocumentDecoding.DecodeStyleSheet(bytes, contentType, DocumentObject?.CharacterSet).Text;
    }

    // Whether the renderer may show a picture it names: asked before each look, so that one document's refusal is never remembered as
    // the picture being missing, nor another's copy shown.
    internal bool RendererMayShow(string address)
    {
        if (_csp is not { IsEmpty: false } && !ProhibitsMixedContent)
        {
            return true;
        }

        // Most addresses are absolute, and need no look at the document's base.
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? url)
            && (!Uri.TryCreate(DocumentObject?.BaseURI, UriKind.Absolute, out Uri? baseUrl) || !Uri.TryCreate(baseUrl, address, out url)))
        {
            return true;
        }

        if (url.Scheme is not ("http" or "https" or "data" or "blob"))
        {
            return true;
        }

        return Secured(url, ResourceKind.Image, fromImageSet: false) is { } secured
            && (_csp is not { IsEmpty: false } policies || policies.AllowsUrl(Destinations.Image, secured, report: false));
    }

    // Mixed Content and Upgrade Insecure Requests; null when the address must not be asked for.
    private Uri? Secured(Uri url, ResourceKind kind, bool fromImageSet) =>
        Secured(url, kind, fromImageSet, UpgradesInsecureRequests, ProhibitsMixedContent);

    internal static Uri? Secured(Uri url, ResourceKind kind, bool fromImageSet, bool upgrades, bool prohibitsMixed)
    {
        if (upgrades)
        {
            url = PolicyResolver.UpgradeInsecure(url);
        }

        if (kind == ResourceKind.Document || !prohibitsMixed || Referrers.IsTrustworthy(url))
        {
            return url;
        }

        return kind is ResourceKind.Image or ResourceKind.Media && !fromImageSet ? PolicyResolver.Upgrade(url) : null;
    }

    // The nonce and referrer policy of the element that names an address.
    private void FromElement(Uri url, ref string? nonce, ref string? referrerPolicy)
    {
        if (Dom is not { } dom || DocumentObject is not { } document || !Uri.TryCreate(document.BaseURI, UriKind.Absolute, out Uri? baseUrl))
        {
            return;
        }

        if (nonce is not null && referrerPolicy is not null)
        {
            return;
        }

        var named = document.QuerySelectorAll("img, link[href]");
        for (uint i = 0; i < named.Length; i++)
        {
            if (named.Item(i) is not Dom.Element element)
            {
                continue;
            }

            // What the element has to give comes first: most have neither, and need no URL parsed.
            string? itsNonce = nonce is null ? Html.CspNonce.Of(dom, MutableNodeOf(element)) : null;
            string? itsPolicy = referrerPolicy is null ? Referrers.Token(element.GetAttribute("referrerpolicy")) : null;
            if ((itsNonce is not null || itsPolicy is not null)
                && element.GetAttribute(element.LocalName == "img" ? "src" : "href") is { } address
                && Html.UrlResolution.TryResolve(baseUrl, address, document.UrlEncoding, out Uri? resolved) && resolved == url)
            {
                nonce ??= itsNonce;
                referrerPolicy ??= itsPolicy;
            }
        }
    }

    // form-action: whether this document's policy lets a form send its entries there.
    internal bool AllowsFormAction(Uri url) => _csp is null
        || _csp.AllowsUrl(Destinations.FormAction, UpgradesInsecureRequests ? PolicyResolver.UpgradeInsecure(url) : url);

    internal bool AllowsCodeGeneration(string source) => _hostEvaluations > 0 || _csp is null || _csp.AllowsEval(source);

    // A load that does not go through the resolver (data: and blob: URLs): true when the policy refuses it.
    internal bool PolicyRefuses(ResourceRequest request) =>
        _csp is not null && request.Url.Scheme is not ("http" or "https") && !PolicyResolver.Permits(_csp, request.Url, request);

    // A worker keeps what its creator's document may do; a data: or blob: worker, which has no response of its own, its policies too.
    internal void InheritWorkerPolicy(bool secure, bool upgrading, CspList? policies)
    {
        _secureCreator = secure;
        _upgradingCreator = upgrading;
        if (policies is not null)
        {
            Csp.CopyFrom(policies);
        }
    }

    // Mixed Content "does settings prohibit mixed security contexts": the document, or one around it, came securely.
    internal bool ProhibitsMixedContent => _secureCreator || OriginString.StartsWith("https:", StringComparison.Ordinal) || DocumentUrl.Scheme == "https"
        || (Navigable?.Parent?.ActiveContext.ProhibitsMixedContent ?? false);

    /// <summary>
    /// Applies the policy headers of the response the document came from (<c>Referrer-Policy</c>, <c>Content-Security-Policy</c> and
    /// <c>Content-Security-Policy-Report-Only</c>). A <c>Navigable</c> does this for the
    /// documents it loads; a host that fetches a document itself calls it before the document's markup is parsed.
    /// </summary>
    /// <param name="headers">The response headers.</param>
    public void ApplyResponseHeaders(IEnumerable<KeyValuePair<string, string>> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ReferrerPolicy = Referrers.Header(Cors.Header(headers, "Referrer-Policy")) ?? ReferrerPolicy;
        _reportingEndpoints = CspReports.Endpoints(headers, DocumentUrl) ?? _reportingEndpoints;
        foreach (KeyValuePair<string, string> header in headers)
        {
            bool enforced = header.Key.Equals("Content-Security-Policy", StringComparison.OrdinalIgnoreCase);
            if (enforced || header.Key.Equals("Content-Security-Policy-Report-Only", StringComparison.OrdinalIgnoreCase))
            {
                Csp.Add(header.Value, !enforced, DocumentUrl);
            }
        }

        ApplySandbox(_csp?.Sandbox ?? Navigation.SandboxFlags.None);
        FeaturePolicy = FeaturePolicy.WithHeaders(headers);
        FullscreenHeader = Navigation.FullscreenPolicy.Declared(headers);
        FullscreenAllowed = FullscreenHeader is null || Navigation.FullscreenPolicy.Matches(FullscreenHeader, OriginString, OriginString);
    }

    private Navigation.DocumentFeaturePolicy? _featurePolicy;

    /// <summary>The document's Permissions Policy, for the features that are asked of it.</summary>
    public Navigation.DocumentFeaturePolicy FeaturePolicy
    {
        get => _featurePolicy ??= Navigation.DocumentFeaturePolicy.Empty(OriginString);
        internal set => _featurePolicy = value;
    }

    // Secure Contexts §3: the document's address is potentially trustworthy and so is that of every document around it. An address that
    // does not reach the network is the host's own, data: apart.
    internal bool IsSecureEnvironment =>
        IsSecureAddress(_documentUrl) && (Navigable?.Parent is not { } parent || parent.ActiveContext.IsSecureEnvironment);

    private bool IsSecureAddress(Uri url) => url.Scheme switch
    {
        "http" or "https" or "ws" or "wss" => Referrers.IsTrustworthy(url),
        "data" => false,
        "blob" => !Uri.TryCreate(url.AbsolutePath, UriKind.Absolute, out Uri? inner) || IsSecureAddress(inner),
        "about" => !Uri.TryCreate(_inheritedOrigin, UriKind.Absolute, out Uri? creator) || IsSecureAddress(creator),
        _ => true,
    };

    // The policies as the headers that would set them.
    internal IReadOnlyList<KeyValuePair<string, string>> PolicyHeaders()
    {
        var headers = new List<KeyValuePair<string, string>>();
        if (ReferrerPolicy.Length > 0)
        {
            headers.Add(new("Referrer-Policy", ReferrerPolicy));
        }

        foreach (CspPolicy policy in Csp.Policies)
        {
            headers.Add(new(policy.ReportOnly ? "Content-Security-Policy-Report-Only" : "Content-Security-Policy", policy.Text));
        }

        return headers;
    }

    // The meta elements in the head of a document that was there before anything watched insertions. They all apply from the start, also
    // to what stands before them.
    private void ApplyParsedPolicies(MutableDocument document)
    {
        for (MutableNode html = document.Root.FirstChild; !html.IsNull; html = html.NextSibling)
        {
            for (MutableNode head = html.FirstChild; !head.IsNull; head = head.NextSibling)
            {
                if (head.Kind == OneHtml.NodeKind.Element && head.LocalName == "head")
                {
                    for (MutableNode meta = head.FirstChild; !meta.IsNull; meta = meta.NextSibling)
                    {
                        if (meta.Kind == OneHtml.NodeKind.Element && meta.Namespace == OneHtml.ElementNamespace.Html && meta.LocalName == "meta")
                        {
                            ApplyMeta(meta);
                        }
                    }
                }
            }
        }
    }

    // A meta element of the document was inserted.
    internal void ApplyMeta(MutableNode meta)
    {
        if (meta.GetAttribute("name") is { } name && name.Equals("referrer", StringComparison.OrdinalIgnoreCase))
        {
            ReferrerPolicy = Referrers.Meta(meta.GetAttribute("content")) ?? ReferrerPolicy;
        }

        // CSP §3.3: only a meta element in the head delivers a policy.
        if (meta.GetAttribute("http-equiv") is { } equivalent && equivalent.Equals("content-security-policy", StringComparison.OrdinalIgnoreCase)
            && meta.Parent is { IsNull: false, LocalName: "head" } && meta.GetAttribute("content") is { } content)
        {
            Csp.Add(content, reportOnly: false, DocumentUrl, fromMeta: true);
        }
    }

    // A document from a local URL (about:, data:, blob:) keeps the policies of the one that made it.
    internal void InheritPolicy(ScriptingContext creator)
    {
        ReferrerPolicy = creator.ReferrerPolicy;
        if (creator._csp is { IsEmpty: false } policies)
        {
            Csp.CopyFrom(policies);
            ApplySandbox(policies.Sandbox);
        }
    }

    // The policies a data: or blob: worker starts with.
    internal CspList? PolicyCopy()
    {
        if (_csp is not { IsEmpty: false })
        {
            return null;
        }

        var copy = new CspList();
        copy.CopyFrom(_csp);
        return copy;
    }
}
