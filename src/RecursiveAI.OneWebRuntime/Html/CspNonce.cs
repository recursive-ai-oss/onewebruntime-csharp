using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Svg;

namespace RecursiveAI.OneWebRuntime.Html;

internal static class CspNonce
{
    /// <summary>
    /// The element's nonce, or null: CSP "is element nonceable" withholds it from an element that looks like it swallowed markup after
    /// an injection left an attribute open.
    /// </summary>
    internal static string? Of(DomHost owner, MutableNode element)
    {
        // The element's slot, which outlives the hidden attribute and is what script sets through "nonce".
        string? nonce = owner.Wrap(element) switch
        {
            HTMLElement html => html.Nonce,
            SVGElement svg => svg.Nonce,
            _ => element.GetAttribute("nonce"),
        };
        if (string.IsNullOrEmpty(nonce))
        {
            return null;
        }

        foreach (MutableAttr attribute in element.Attributes)
        {
            if (Suspicious(attribute.LocalName) || Suspicious(attribute.Value))
            {
                return null;
            }
        }

        return nonce;
    }

    private static bool Suspicious(string? text) => text is not null
        && (text.Contains("<script", System.StringComparison.OrdinalIgnoreCase) || text.Contains("<style", System.StringComparison.OrdinalIgnoreCase));
}
