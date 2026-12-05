using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// Chooses between the HTML and the XML flavour of the fragment parsing and serializing algorithms (DOM Parsing and Serialization §2.3,
/// HTML §13.3 and §13.4: the algorithms "parse a fragment" and "serialize a fragment" use the XML syntax when the node's document is an XML
/// document). <c>innerHTML</c>, <c>outerHTML</c>, <c>insertAdjacentHTML</c>, <c>getHTML</c> and the <c>*HTMLUnsafe</c> methods go through here.
/// </summary>
internal static class MarkupFragments
{
    /// <summary>Parses <paramref name="markup"/> as the content of <paramref name="context"/>; XML syntax in an XML document.</summary>
    public static MutableNode Parse(MutableDocument doc, string markup, MutableNode context, bool allowDeclarativeShadowRoots = false) =>
        doc.IsXmlDocument ? doc.ParseXmlFragment(markup, context) : doc.ParseFragment(markup, context, allowDeclarativeShadowRoots);

    /// <summary>The serialization of the children of <paramref name="node"/> (the <c>innerHTML</c> getter); XML with the well-formed flag in an XML document.</summary>
    public static string SerializeChildren(MutableDocument doc, MutableNode node) =>
        doc.IsXmlDocument ? node.SerializeChildrenToXml(true) : doc.SerializeChildren(node);

    /// <summary>The serialization of <paramref name="node"/> itself (the <c>outerHTML</c> getter).</summary>
    public static string SerializeNode(MutableDocument doc, MutableNode node) =>
        doc.IsXmlDocument ? node.SerializeToXml(true) : doc.SerializeNode(node);

    /// <summary>Replaces the children of <paramref name="node"/> with the parsed markup (the <c>innerHTML</c> setter).</summary>
    public static void SetInner(MutableDocument doc, MutableNode node, string markup)
    {
        if (doc.IsXmlDocument)
        {
            node.SetInnerXml(markup);
        }
        else
        {
            node.SetInnerHtml(markup);
        }
    }

    /// <summary>Replaces the children of <paramref name="node"/> with markup that may hold declarative shadow roots (<c>setHTMLUnsafe</c>).</summary>
    public static void SetInnerUnsafe(MutableDocument doc, MutableNode node, string markup)
    {
        if (doc.IsXmlDocument)
        {
            node.SetInnerXml(markup);
        }
        else
        {
            node.SetHtmlUnsafe(markup);
        }
    }

    /// <summary>The <c>insertAdjacentHTML</c> steps (DOM Parsing §2.4) with the fragment parsed by the document's syntax.</summary>
    public static void InsertAdjacent(MutableDocument doc, MutableNode element, InsertPosition position, string markup)
    {
        if (!doc.IsXmlDocument)
        {
            element.InsertAdjacentHtml(position, markup);
            return;
        }

        bool beside = position is InsertPosition.BeforeBegin or InsertPosition.AfterEnd;
        MutableNode parent = element.Parent;
        MutableNode context = beside ? (parent.Kind == NodeKind.Element ? parent : doc.CreateElement("body")) : element;
        MutableNode fragment = doc.ParseXmlFragment(markup, context);
        switch (position)
        {
            case InsertPosition.BeforeBegin:
                parent.InsertBefore(fragment, element);
                break;
            case InsertPosition.AfterBegin:
                element.PrependChild(fragment);
                break;
            case InsertPosition.BeforeEnd:
                element.AppendChild(fragment);
                break;
            default:
                parent.InsertBefore(fragment, element.NextSibling);
                break;
        }
    }
}
