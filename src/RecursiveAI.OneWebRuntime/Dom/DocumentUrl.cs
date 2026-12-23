using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

public partial class Document
{
    private string? _urlOverride;
    private long _baseVersion = -1;
    private readonly List<MutableNode> _baseElements = [];

    /// <summary>
    /// Sets the document's URL (HTML §7.4.1 "the document's URL"). A host calls it when it loads a document; until then the URL is
    /// <c>about:blank</c>. Navigation is not part of this library, so the value is not validated beyond being non-empty.
    /// </summary>
    /// <param name="url">The serialized URL.</param>
    public void SetDocumentUrl(string url)
    {
        ArgumentException.ThrowIfNullOrEmpty(url);
        _urlOverride = url;
    }

    /// <summary>The document's URL: the one a host set explicitly, else the address the owning environment loaded, else <c>about:blank</c>.</summary>
    private string _url => _urlOverride ?? Ctx.DocumentUrl?.AbsoluteUri ?? "about:blank";

    /// <summary>Implements <c>URL</c>.</summary>
    public virtual partial string URL => _url;

    /// <summary>Implements <c>documentURI</c>.</summary>
    public virtual partial string DocumentURI => _url;

    /// <summary>The document base URL (HTML §2.5.1): the first <c>base</c> element with an <c>href</c> resolved against the document URL, else the document URL.</summary>
    internal string BaseUrl
    {
        get
        {
            var doc = Ctx.Document;
            if (_baseVersion != doc.TreeVersion)
            {
                _baseElements.Clear();
                for (var n = doc.Root; !n.IsNull; n = DomHost.NextInTree(n, doc.Root))
                {
                    if (n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html && n.LocalName == "base")
                    {
                        _baseElements.Add(n);
                    }
                }
                _baseVersion = doc.TreeVersion;
            }
            // An about:blank or srcdoc document resolves against its creator's base URL.
            string fallback = Ctx.Scripting is { FallbackBaseUrl: { } inherited } scripting && ReferenceEquals(scripting.DocumentObject, this) ? inherited : _url;
            foreach (var b in _baseElements)
            {
                var href = b.GetAttribute("href");
                if (href is not null)
                {
                    string resolved = UrlResolution.Resolve(href, fallback, UrlEncoding) ?? fallback;
                    return Ctx.Scripting is { } owner && ReferenceEquals(owner.DocumentObject, this) && !owner.AllowsBase(resolved) ? fallback : resolved;
                }
            }
            return fallback;
        }
    }
}

public partial class Element
{
    internal Dictionary<string, DOMTokenList>? ReflectedLists;
    internal Dictionary<string, Element>? ExplicitReferences;
    internal Dictionary<string, IReadOnlyList<Element>>? ExplicitReferenceLists;

    /// <summary>The element's node document.</summary>
    internal Document NodeDocument => (Document)Ctx.Wrap(Doc.Root)!;
}
