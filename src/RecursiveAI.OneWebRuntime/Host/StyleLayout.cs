using System.Diagnostics.CodeAnalysis;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Host;

// A layout provider whose renderer keeps the document's styles: script reads those, so that the document computes no second set.
internal interface IStyleLayout
{
    // The styles as of the document's current state (its edits, media and form state), and element's node in the tree they are of.
    // Boxes need not be laid out. False when the provider has no styles to hand out; the document then computes its own.
    bool TryGetStyles(MutableNode element, [NotNullWhen(true)] out DocumentStyles? styles, out RecursiveAI.OneHtml.Node node);
}
