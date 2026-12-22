using System.Linq;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Url;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The activation behaviour of <c>a</c> and <c>area</c> elements with an <c>href</c> (HTML §4.6.? "follow the hyperlink"): a click that no listener
/// cancelled navigates the document's navigable to the link's URL.
/// </summary>
/// <remarks>
/// Only a document shown by a <see cref="global::RecursiveAI.OneWebRuntime.Navigation.Navigable"/> follows links: a document on its own leaves them to its host, which may have its own
/// idea of what a click on a link does. Links with a <c>target</c> other than <c>_self</c>, <c>_parent</c> and <c>_top</c> (a named or new browsing context)
/// do nothing yet. <c>rel=noopener</c> and <c>referrerpolicy</c> are not consulted.
/// </remarks>
internal sealed class HyperlinkActivation(DomHost owner) : ActivationBehavior
{
    internal static bool IsHyperlink(MutableNode n) =>
        n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html && n.LocalName is "a" or "area";

    /// <summary>Registers the behaviour on <paramref name="n"/> when it is an <c>a</c> or <c>area</c> element.</summary>
    public void Register(MutableNode n)
    {
        if (IsHyperlink(n))
        {
            n.SetActivationBehavior(this);
        }
    }

    public override void Activate(MutableNode element, DomEvent e)
    {
        if (owner.Scripting is not { Navigable: not null } scripting || !IsHyperlink(element) || owner.Wrap(element) is not Element link)
        {
            return;
        }

        // "Follow the hyperlink": no href, an href that does not parse or another browsing context's target do nothing here.
        string? href = link.GetAttribute("href");
        if (href is null)
        {
            return;
        }

        string target = (link.GetAttribute("target") ?? string.Empty).Trim();
        if (target.Length > 0 && !target.Equals("_self", System.StringComparison.OrdinalIgnoreCase) && !target.Equals("_top", System.StringComparison.OrdinalIgnoreCase) && !target.Equals("_parent", System.StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        UrlRecord? url = UrlParser.Parse(href, UrlParser.Parse(link.NodeDocument.BaseUrl, null));
        if (url is not null)
        {
            bool noReferrer = (link.GetAttribute("rel") ?? string.Empty).Split(' ', System.StringSplitOptions.RemoveEmptyEntries)
                .Any(t => t.Equals("noreferrer", System.StringComparison.OrdinalIgnoreCase));
            scripting.SessionHistory.Navigate(url, replace: false, link.GetAttribute("download"), noReferrer);
        }
    }
}
