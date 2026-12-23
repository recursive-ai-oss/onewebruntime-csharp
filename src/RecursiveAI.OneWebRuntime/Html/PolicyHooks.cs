using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Svg;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

// Policies a meta element delivers take effect when it is inserted and stay when it is removed.
internal sealed class PolicyHooks(DomHost owner) : MutationHooks
{
    // HTML "cloning steps": a copy keeps the nonce its original had hidden.
    public override void CloningSteps(MutableNode copy, MutableNode source, bool subtree)
    {
        for (MutableNode from = source, to = copy; !from.IsNull && !to.IsNull;
            from = subtree ? DomHost.NextInTree(from, source) : default, to = subtree ? DomHost.NextInTree(to, copy) : default)
        {
            if (from.Kind == NodeKind.Element && from.GetAttribute("nonce") is { Length: 0 } && CspNonce.Of(owner, from) is { } nonce)
            {
                switch (owner.Wrap(to))
                {
                    case HTMLElement html:
                        html.Nonce = nonce;
                        break;
                    case SVGElement svg:
                        svg.Nonce = nonce;
                        break;
                }
            }
        }
    }

    public override void InsertionSteps(MutableNode inserted)
    {
        if (inserted.Kind == NodeKind.Element && inserted.Namespace == ElementNamespace.Html && inserted.LocalName == "meta" && inserted.IsConnected)
        {
            owner.Scripting?.ApplyMeta(inserted);
        }

        // HTML nonce hiding: under a policy from a header, a connected element keeps its nonce out of reach of selectors and markup.
        if (inserted.Kind == NodeKind.Element && inserted.IsConnected && !string.IsNullOrEmpty(inserted.GetAttribute("nonce"))
            && owner.Scripting?.HidesNonces == true)
        {
            switch (owner.Wrap(inserted))
            {
                case HTMLElement html:
                    html.HideNonce();
                    break;
                case SVGElement svg:
                    svg.HideNonce();
                    break;
            }
        }
    }
}
