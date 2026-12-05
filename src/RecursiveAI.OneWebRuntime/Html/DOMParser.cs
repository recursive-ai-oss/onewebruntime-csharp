using System;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// <c>DOMParser</c> (HTML §8.5.1 "DOM parsing"): turns markup into a new document without a browsing context, in which scripts do not run.
/// </summary>
/// <remarks>
/// <c>text/html</c> parses with the HTML parser with scripting disabled. The XML types follow the DOM parser of the mutable layer: they are
/// parsed as XML when that library has an XML parser and throw <c>NotSupportedError</c> otherwise. Threading: event-loop thread only.
/// </remarks>
public partial class DOMParser
{
    private DomHost _host = null!;

    private partial void Construct() => _host = DomHost.ForConstructor();

    /// <summary>Implements <c>parseFromString(string, type)</c>.</summary>
    /// <param name="string">The markup.</param>
    /// <param name="type">The content type to parse as.</param>
    /// <exception cref="DomException"><c>NotSupportedError</c> for an XML type when no XML parser is available.</exception>
    public virtual partial Document ParseFromString(string @string, DOMParserSupportedType type)
    {
        ArgumentNullException.ThrowIfNull(@string);
        return Node.Run(() =>
        {
            var mutable = RecursiveAI.OneHtml.Mutation.MutableDocument.ParseFromString(@string, type.ToIdlString());
            var sibling = _host.CreateSibling(mutable);
            // HTML §8.5.1 step 2: the new document's URL is the URL of the document that made the parser.
            sibling.DocumentUrl = _host.DocumentUrl;
            return sibling.DocumentObject;
        });
    }
}
