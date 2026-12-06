using System;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

// The "unsafe" HTML setters of Element and ShadowRoot (HTML 13.4.2 and 13.4.3): the markup is parsed with declarative shadow roots allowed
// and nothing is sanitized, because the sanitizer API is outside this library's app tier. Scripts parsed here stay inert, as for innerHTML.
public partial class Element
{
    /// <summary>The node the fragment goes into: a template's content for a template, else the element itself.</summary>
    private MutableNode FragmentTarget =>
        MNode.Namespace == ElementNamespace.Html && MNode.LocalName == "template" && !MNode.TemplateContent.IsNull ? MNode.TemplateContent : MNode;

    /// <summary>Implements <c>setHTMLUnsafe</c>: replaces the children with the nodes parsed from <paramref name="html"/>.</summary>
    protected virtual partial void SetHTMLUnsafeCore(string html, SetHTMLUnsafeOptions? options)
    {
        ArgumentNullException.ThrowIfNull(html);
        RunInert(() => MarkupFragments.SetInnerUnsafe(Doc, MNode, html));
    }

    /// <summary>Implements <c>appendHTMLUnsafe</c>: parses <paramref name="html"/> in this element's context and appends the nodes.</summary>
    protected virtual partial void AppendHTMLUnsafeCore(string html, SetHTMLUnsafeOptions? options)
    {
        ArgumentNullException.ThrowIfNull(html);
        RunInert(() => FragmentTarget.AppendChild(MarkupFragments.Parse(Doc, html, MNode, true)));
    }

    /// <summary>Implements <c>prependHTMLUnsafe</c>: parses <paramref name="html"/> in this element's context and inserts the nodes first.</summary>
    protected virtual partial void PrependHTMLUnsafeCore(string html, SetHTMLUnsafeOptions? options)
    {
        ArgumentNullException.ThrowIfNull(html);
        RunInert(() => FragmentTarget.PrependChild(MarkupFragments.Parse(Doc, html, MNode, true)));
    }

    /// <summary>Implements <c>beforeHTMLUnsafe</c>: parses in the parent's context and inserts the nodes before this element.</summary>
    protected virtual partial void BeforeHTMLUnsafeCore(string html, SetHTMLUnsafeOptions? options)
    {
        ArgumentNullException.ThrowIfNull(html);
        RunInert(() =>
        {
            var parent = MNode.Parent;
            if (parent.IsNull)
            {
                return;
            }
            parent.InsertBefore(MarkupFragments.Parse(Doc, html, ContextFor(parent), true), MNode);
        });
    }

    /// <summary>Implements <c>afterHTMLUnsafe</c>: parses in the parent's context and inserts the nodes after this element.</summary>
    protected virtual partial void AfterHTMLUnsafeCore(string html, SetHTMLUnsafeOptions? options)
    {
        ArgumentNullException.ThrowIfNull(html);
        RunInert(() =>
        {
            var parent = MNode.Parent;
            if (parent.IsNull)
            {
                return;
            }
            parent.InsertBefore(MarkupFragments.Parse(Doc, html, ContextFor(parent), true), MNode.NextSibling);
        });
    }

    /// <summary>Implements <c>replaceWithHTMLUnsafe</c>: parses in the parent's context and replaces this element with the nodes.</summary>
    protected virtual partial void ReplaceWithHTMLUnsafeCore(string html, SetHTMLUnsafeOptions? options)
    {
        ArgumentNullException.ThrowIfNull(html);
        RunInert(() =>
        {
            var parent = MNode.Parent;
            if (parent.IsNull)
            {
                return;
            }
            parent.ReplaceChild(MarkupFragments.Parse(Doc, html, ContextFor(parent), true), MNode);
        });
    }

    // DOM Parsing: the fragment parser's context is the parent element; a document or fragment parent has none, so body stands in.
    private MutableNode ContextFor(MutableNode parent) => parent.Kind == NodeKind.Element ? parent : Doc.CreateElement("body");
}

public partial class ShadowRoot
{
    /// <summary>Implements <c>setHTMLUnsafe</c>: replaces the root's children with the nodes parsed from <paramref name="html"/> in the host's context.</summary>
    protected virtual partial void SetHTMLUnsafeCore(string html, SetHTMLUnsafeOptions? options)
    {
        ArgumentNullException.ThrowIfNull(html);
        RunInert(() => MarkupFragments.SetInnerUnsafe(Doc, MNode, html));
    }

    /// <summary>Implements <c>appendHTMLUnsafe</c>.</summary>
    protected virtual partial void AppendHTMLUnsafeCore(string html, SetHTMLUnsafeOptions? options)
    {
        ArgumentNullException.ThrowIfNull(html);
        RunInert(() => MNode.AppendChild(MarkupFragments.Parse(Doc, html, MNode.Host, true)));
    }

    /// <summary>Implements <c>prependHTMLUnsafe</c>.</summary>
    protected virtual partial void PrependHTMLUnsafeCore(string html, SetHTMLUnsafeOptions? options)
    {
        ArgumentNullException.ThrowIfNull(html);
        RunInert(() => MNode.PrependChild(MarkupFragments.Parse(Doc, html, MNode.Host, true)));
    }

    /// <summary>Implements <c>getHTML(options)</c>: the serialization of the root's children, with shadow roots written as the options say.</summary>
    public virtual partial string GetHTML(GetHTMLOptions? options)
    {
        if (Doc.IsXmlDocument)
        {
            // HTML §13.3 fragment serializing algorithm: the XML syntax in an XML document; declarative shadow roots do not exist there.
            return Run(() => MNode.SerializeChildrenToXml(true));
        }

        System.Collections.Generic.List<MutableNode>? roots = null;
        if (options is { ShadowRoots.Count: > 0 })
        {
            roots = new System.Collections.Generic.List<MutableNode>(options.ShadowRoots.Count);
            foreach (var r in options.ShadowRoots)
            {
                roots.Add(r.MNode);
            }
        }
        return MNode.GetHtml(options?.SerializableShadowRoots ?? false, roots);
    }
}

public partial class Document
{
    /// <summary>
    /// Implements <c>Document.parseHTMLUnsafe(html)</c> (HTML §13.4.1): a new document without a browsing context, parsed with scripting
    /// disabled and declarative shadow roots allowed. Nothing is sanitized: the sanitizer API is outside this library's app tier.
    /// </summary>
    /// <exception cref="InvalidOperationException">No document is active on this thread.</exception>
    public static partial Document ParseHTMLUnsafe(string html, ParseHTMLUnsafeOptions? options)
    {
        ArgumentNullException.ThrowIfNull(html);
        var host = DomHost.ForConstructor();
        return Node.Run(() =>
        {
            var mutable = MutableDocument.ParseFromString(html, "text/html", declarativeShadowRoots: true);
            var sibling = host.CreateSibling(mutable, NewDocument());
            sibling.DocumentUrl = host.DocumentUrl;
            return sibling.DocumentObject;
        });
    }
}
