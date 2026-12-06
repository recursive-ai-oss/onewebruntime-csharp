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
    [System.ThreadStatic]
    private static int s_inertDepth;

    /// <summary>True while nodes made by the fragment parser are being inserted: script elements among them are "already started" (HTML §13.4).</summary>
    internal static bool InsertingParsedFragment => s_inertDepth > 0;

    /// <summary>Runs <paramref name="insert"/>, which inserts nodes the fragment parser made.</summary>
    internal static void Inert(System.Action insert)
    {
        s_inertDepth++;
        try
        {
            insert();
        }
        finally
        {
            s_inertDepth--;
        }
    }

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

        // HTML §13.4: the XML fragment parsing algorithm, in the context the nodes go into.
        element.InsertAdjacentXml(position, markup);
    }
}
