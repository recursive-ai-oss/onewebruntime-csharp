using System;
using System.Linq;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Navigation;
using RecursiveAI.OneWebRuntime.Url;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The activation behaviour of <c>a</c> and <c>area</c> elements with an <c>href</c> (HTML §4.6.? "follow the hyperlink"): a click that no listener
/// cancelled navigates the document's navigable to the link's URL.
/// </summary>
/// <remarks>
/// Only a document shown by a <see cref="global::RecursiveAI.OneWebRuntime.Navigation.Navigable"/> follows links: a document on its own leaves them to its host, which may have its own
/// idea of what a click on a link does. A <c>target</c> goes to the window of that name or to a new one. 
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

        UrlRecord? url = UrlParser.Parse(href, UrlParser.Parse(link.NodeDocument.BaseUrl, null), link.NodeDocument.UrlEncoding);
        if (url is null)
        {
            return;
        }

        // A download stays in this window whatever the target says.
        string? download = link.GetAttribute("download");
        string target = download is null ? LinkTarget.Of(link.GetAttribute("target") ?? link.NodeDocument.BaseTarget) : string.Empty;
        LinkTarget.Relation(link.GetAttribute("rel"), target, out bool noOpener, out bool noReferrer);
        Uri? address = url.Scheme == "about" && url.Serialize().StartsWith("about:blank", StringComparison.Ordinal) ? null : SessionHistory.AsUri(url);
        Navigable navigable = scripting.Navigable;
        Navigable? chosen = navigable.ChooseTarget(scripting, target, address, noOpener, noReferrer, out bool created);
        if (chosen == navigable)
        {
            scripting.SessionHistory.Navigate(url, replace: false, download, noReferrer, Fetch.Referrers.Token(link.GetAttribute("referrerpolicy")));
        }
        else if (chosen is not null && !(created && address is null))
        {
            var request = new NavigationRequest(SessionHistory.AsUri(url), NavigationKind.Push)
            {
                Referrer = noReferrer ? null : scripting.DocumentUrl,
                ReferrerPolicy = Fetch.Referrers.Token(link.GetAttribute("referrerpolicy")),
            };
            chosen.NavigateFrom(scripting, request);
        }
    }
}

/// <summary>The target and <c>rel</c> rules links and forms share (HTML §4.6.? "get an element's target" and "get an element's noopener").</summary>
internal static class LinkTarget
{
    /// <summary>The target name, with what looks like unclosed markup turned into a new window.</summary>
    internal static string Of(string target) => target.AsSpan().IndexOfAny('\t', '\n', '\r') >= 0 && target.Contains('<', StringComparison.Ordinal) ? "_blank" : target;

    internal static void Relation(string? rel, string target, out bool noOpener, out bool noReferrer)
    {
        string[] tokens = (rel ?? string.Empty).Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
        noReferrer = tokens.Contains("noreferrer", StringComparer.OrdinalIgnoreCase);
        noOpener = noReferrer || tokens.Contains("noopener", StringComparer.OrdinalIgnoreCase)
            || (!tokens.Contains("opener", StringComparer.OrdinalIgnoreCase) && target.Equals("_blank", StringComparison.OrdinalIgnoreCase));
    }
}
