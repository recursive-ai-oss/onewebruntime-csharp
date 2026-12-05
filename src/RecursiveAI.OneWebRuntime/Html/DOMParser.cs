using System;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// <c>DOMParser</c> (HTML §8.5.1 "DOM parsing"): turns markup into a new document without a browsing context, in which scripts do not run.
/// </summary>
/// <remarks>
/// <c>text/html</c> parses with the HTML parser with scripting disabled. <c>text/xml</c>, <c>application/xml</c>, <c>application/xhtml+xml</c> and
/// <c>image/svg+xml</c> parse as XML (HTML §14.2); text that is not well-formed gives a document whose root is a <c>parsererror</c> element
/// instead of an exception. Threading: event-loop thread only.
/// </remarks>
public partial class DOMParser
{
    private DomHost _host = null!;

    private partial void Construct() => _host = DomHost.ForConstructor();

    /// <summary>Implements <c>parseFromString(string, type)</c>.</summary>
    /// <param name="string">The markup.</param>
    /// <param name="type">The content type to parse as.</param>
    /// <exception cref="DomException"><c>LimitExceeded</c> when the input is larger than the parser limits allow.</exception>
    public virtual partial Document ParseFromString(string @string, DOMParserSupportedType type)
    {
        ArgumentNullException.ThrowIfNull(@string);
        return Node.Run(() =>
        {
            var mutable = RecursiveAI.OneHtml.Mutation.MutableDocument.ParseFromString(@string, type.ToIdlString());
            // DOM Parsing §2.? : the result is a Document, also for the XML types (not an XMLDocument).
            var sibling = _host.CreateSibling(mutable, Document.NewDocument());
            // HTML §8.5.1 step 2: the new document's URL is the URL of the document that made the parser.
            sibling.DocumentUrl = _host.DocumentUrl;
            return sibling.DocumentObject;
        });
    }
}
