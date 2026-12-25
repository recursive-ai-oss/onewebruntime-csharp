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
/// idea of what a click on a link does. A <c>target</c> goes to the window of that name or to a new one;
/// a click with Control or Shift, or with the middle button, asks for a new tab or window instead (<see cref="WindowDisposition"/>).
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

    /// <summary>The nearest <c>a</c> or <c>area</c> element above <paramref name="n"/> on a click's way up, through slots and shadow hosts.</summary>
    internal static MutableNode LinkAround(MutableNode n)
    {
        do
        {
            n = global::RecursiveAI.OneWebRuntime.Dom.Document.FlatParent(n);
        }
        while (!n.IsNull && !IsHyperlink(n));
        return n;
    }

    public override void Activate(MutableNode element, DomEvent e)
    {
        // A click on the built-in controls of a video or audio inside the link works the control and nothing else.
        if (owner.InputBridge?.IsMediaControlsClick(e) != true)
        {
            FollowFrom(element, e);
        }
    }

    /// <summary>
    /// Follows the link <paramref name="element"/>, or, for one with no <c>href</c>, the nearest one above it that has one when the click
    /// bubbles that far. <paramref name="e"/> is the click, whose button and modifiers say where the link opens.
    /// </summary>
    internal void FollowFrom(MutableNode element, DomEvent e)
    {
        var mouse = e as MouseEvent;
        FollowFrom(element, e.IsTrusted, e.Bubbles, mouse?.Button ?? 0, mouse?.Modifiers ?? EventModifiers.None);
    }

    /// <summary>
    /// As <see cref="FollowFrom(MutableNode, DomEvent)"/>. <paramref name="trusted"/>: a person made the click, not script.
    /// <paramref name="button"/> and <paramref name="modifiers"/> are the click's.
    /// </summary>
    internal void FollowFrom(MutableNode element, bool trusted, bool bubbles, int button, EventModifiers modifiers)
    {
        if (owner.Scripting is not { Navigable: not null } scripting)
        {
            return;
        }

        while (!element.IsNull && !(IsHyperlink(element) && element.HasAttribute("href")))
        {
            element = bubbles ? LinkAround(element) : default;
        }

        if (element.IsNull || owner.Wrap(element) is not Element link)
        {
            return;
        }

        // "Follow the hyperlink": an href that does not parse or another browsing context's target do nothing here.
        string href = link.GetAttribute("href")!;

        UrlRecord? url = UrlParser.Parse(href, UrlParser.Parse(link.NodeDocument.BaseUrl, null), link.NodeDocument.UrlEncoding);
        if (url is null)
        {
            return;
        }

        // A download stays in this window whatever the target and the modifiers say.
        string? download = link.GetAttribute("download");
        WindowDisposition disposition = WindowDisposition.Default;
        if (download is null)
        {
            bool metaTabs = scripting.Navigable.MetaKeyOpensTabs;
            bool tab = button == 1 || (modifiers & (metaTabs ? EventModifiers.Meta : EventModifiers.Control)) != 0;
            bool shift = (modifiers & EventModifiers.Shift) != 0;
            bool alt = (modifiers & EventModifiers.Alt) != 0;
            if (tab)
            {
                disposition = shift || alt ? WindowDisposition.ForegroundTab : WindowDisposition.BackgroundTab;
            }
            else if (shift)
            {
                disposition = WindowDisposition.NewWindow;
            }
            else if (alt)
            {
                // Alt alone asks a browser to save the link rather than follow it; the page stays.
                return;
            }
        }

        // A link the person sends elsewhere opens in a window of its own, with no opener and no name; a script URL has nothing to run there.
        bool elsewhere = disposition != WindowDisposition.Default;
        if (elsewhere && url.Scheme == "javascript")
        {
            return;
        }

        string target = elsewhere ? "_blank" : download is null ? LinkTarget.Of(link.GetAttribute("target") ?? link.NodeDocument.BaseTarget) : string.Empty;
        LinkTarget.Relation(link.GetAttribute("rel"), target, out bool noOpener, out bool noReferrer);
        noOpener |= elsewhere;
        Uri? address = url.Scheme == "about" && url.Serialize().StartsWith("about:blank", StringComparison.Ordinal) ? null : SessionHistory.AsUri(url);
        Navigable navigable = scripting.Navigable;
        Navigable? chosen = navigable.ChooseTarget(scripting, target, address, noOpener, noReferrer, out bool created, disposition: disposition);
        if (chosen == navigable)
        {
            scripting.SessionHistory.Navigate(url, replace: false, download, noReferrer, Fetch.Referrers.Token(link.GetAttribute("referrerpolicy")),
                link, trusted);
        }
        else if (chosen is not null && !(created && address is null))
        {
            var request = new NavigationRequest(SessionHistory.AsUri(url), NavigationKind.Push)
            {
                SourceElement = link,
                UserInitiated = trusted,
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
