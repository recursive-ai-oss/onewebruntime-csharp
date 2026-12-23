using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Host;

// A layout provider whose renderer keeps the document's styles: script reads those, so that the document computes no second set.
internal interface IStyleLayout
{
    // The styles as of the document's current state (its edits, media and form state), and element's node in the tree they are of.
    // Boxes need not be laid out, and the styles hold no animated values. False when the provider has no styles for the current
    // state (it is in the middle of an update); the document then computes its own.
    bool TryGetStyles(MutableNode element, [NotNullWhen(true)] out DocumentStyles? styles, out RecursiveAI.OneHtml.Node node);

    // The names registered with CSS.registerProperty; taken in by the next read or update.
    void SetRegisteredProperties(IReadOnlyList<RegisteredProperty> properties);

    // False only while no animation or transition has run or been made by script, so that no element has an animated value.
    bool MayAnimate { get; }

    // True when hover or focus moved since the last rendering update: the styles may not show it yet.
    bool StatesMoved { get; }
}
