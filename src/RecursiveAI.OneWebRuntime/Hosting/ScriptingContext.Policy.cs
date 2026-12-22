using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Fetch;

namespace RecursiveAI.OneWebRuntime.Hosting;

// The document's policy container (HTML §7.1.5): what its response and its markup say about its own loads.
public sealed partial class ScriptingContext
{
    /// <summary>The document's referrer policy; empty for the default.</summary>
    internal string ReferrerPolicy { get; private set; } = string.Empty;

    // Mixed Content "does settings prohibit mixed security contexts": the document, or one around it, came securely.
    internal bool ProhibitsMixedContent => OriginString.StartsWith("https:", StringComparison.Ordinal) || DocumentUrl.Scheme == "https"
        || (Navigable?.Parent?.ActiveContext.ProhibitsMixedContent ?? false);

    /// <summary>
    /// Applies the policy headers of the response the document came from (<c>Referrer-Policy</c>). A <c>Navigable</c> does this for the
    /// documents it loads; a host that fetches a document itself calls it before the document's markup is parsed.
    /// </summary>
    /// <param name="headers">The response headers.</param>
    public void ApplyResponseHeaders(IEnumerable<KeyValuePair<string, string>> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ReferrerPolicy = Referrers.Header(Cors.Header(headers, "Referrer-Policy")) ?? ReferrerPolicy;
    }

    // The policies as the headers that would set them.
    internal IReadOnlyList<KeyValuePair<string, string>> PolicyHeaders() =>
        ReferrerPolicy.Length == 0 ? [] : [new("Referrer-Policy", ReferrerPolicy)];

    // A meta element of the document was inserted.
    internal void ApplyMeta(MutableNode meta)
    {
        if (meta.GetAttribute("name") is { } name && name.Equals("referrer", StringComparison.OrdinalIgnoreCase))
        {
            ReferrerPolicy = Referrers.Meta(meta.GetAttribute("content")) ?? ReferrerPolicy;
        }
    }

    // An about: or blob-like document with no response of its own keeps its creator's policies.
    internal void InheritPolicy(ScriptingContext creator) => ReferrerPolicy = creator.ReferrerPolicy;
}
