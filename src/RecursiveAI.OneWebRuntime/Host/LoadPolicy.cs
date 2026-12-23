using System;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// A subresource load a host is about to make for a document by itself (a preload scan, a renderer's read), as asked of
/// <see cref="Hosting.ScriptingContext.CheckLoad"/>.
/// </summary>
public sealed class LoadCheck
{
    /// <summary>Creates the question.</summary>
    /// <param name="kind">What the load is for, which decides the policy directive and whether mixed content is upgraded.</param>
    /// <param name="url">The absolute URL; after a redirect, the URL redirected to.</param>
    public LoadCheck(ResourceKind kind, Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        Kind = kind;
        Url = url;
    }

    /// <summary>What the load is for.</summary>
    public ResourceKind Kind { get; }

    /// <summary>The URL to judge.</summary>
    public Uri Url { get; }

    /// <summary>The nonce of the element that names the resource.</summary>
    public string? Nonce { get; init; }

    /// <summary>The element's integrity metadata, empty when none.</summary>
    public string Integrity { get; init; } = "";

    /// <summary>The URL first asked for, when <see cref="Url"/> is where a redirect leads; null otherwise.</summary>
    public Uri? RedirectedFrom { get; init; }

    /// <summary>The referrer policy of the element or <c>meta</c> that names the resource; null for the document's.</summary>
    public string? ReferrerPolicy { get; init; }

    /// <summary>True when the parser inserted the element that names the resource (<c>'strict-dynamic'</c> trusts no such script by address).</summary>
    public bool ParserInserted { get; init; }

    /// <summary>True for a picture chosen by <c>srcset</c> or <c>picture</c>, which mixed content rules do not upgrade.</summary>
    public bool FromImageSet { get; init; }

    /// <summary>
    /// True when the load is known by its address alone, as a renderer's reads are: a <c>link</c> or <c>img</c> element of the document that
    /// names <see cref="RedirectedFrom"/> or else <see cref="Url"/> gives the nonce and referrer policy not set here. This reads the
    /// document, so it is for the document's thread only.
    /// </summary>
    public bool ByAddress { get; init; }

    /// <summary>
    /// Whether violations are reported, as for the document's own loads (the default). False for a guess, or for a load the document also makes
    /// itself and reports.
    /// </summary>
    public bool Report { get; init; } = true;
}

/// <summary>The answer of <see cref="Hosting.ScriptingContext.CheckLoad"/>.</summary>
/// <param name="Url">The URL to fetch, upgraded to a secure scheme where the policies say so; null when the load is refused.</param>
/// <param name="Referrer">The referrer to send, or null for none.</param>
public readonly record struct LoadDecision(Uri? Url, Uri? Referrer)
{
    /// <summary>True when the load may be made.</summary>
    public bool Allowed => Url is not null;
}
