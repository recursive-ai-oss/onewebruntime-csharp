using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Html;

internal static class CspNonce
{
    /// <summary>
    /// The element's nonce, or null: CSP "is element nonceable" withholds it from an element that looks like it swallowed markup after
    /// an injection left an attribute open.
    /// </summary>
    internal static string? Of(MutableNode element)
    {
        string? nonce = element.GetAttribute("nonce");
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
