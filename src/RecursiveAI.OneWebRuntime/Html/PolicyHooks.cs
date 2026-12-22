using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

// Policies a meta element delivers take effect when it is inserted and stay when it is removed.
internal sealed class PolicyHooks(DomHost owner) : MutationHooks
{
    public override void InsertionSteps(MutableNode inserted)
    {
        if (inserted.Kind == NodeKind.Element && inserted.Namespace == ElementNamespace.Html && inserted.LocalName == "meta" && inserted.IsConnected)
        {
            owner.Scripting?.ApplyMeta(inserted);
        }
    }
}
