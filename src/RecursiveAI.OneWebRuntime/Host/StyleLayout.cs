using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Host;

// A layout provider whose renderer keeps the document's styles: script reads those, so that the document computes no second set.
internal interface IMediaControlsLayout
{
    /// <summary>Whether a viewport point is on the built-in controls drawn for a video or audio element.</summary>
    bool IsOnMediaControls(MutableNode media, double x, double y);
}

internal interface IStyleLayout
{
    // The styles as of the document's current state (its edits, media and form state), and element's node in the tree they are of.
    // Boxes need not be laid out, and the styles hold no animated values. False when the provider has no styles for the current
    // state (it is in the middle of an update); the document then computes its own.
    bool TryGetStyles(MutableNode element, [NotNullWhen(true)] out DocumentStyles? styles, out RecursiveAI.OneHtml.Node node);

    // The names registered with CSS.registerProperty; taken in by the next read or update.
    void SetRegisteredProperties(IReadOnlyList<RegisteredProperty> properties);

    // True when script has made an animation of the element: its values may be animated though no style declares it.
    bool HasScriptAnimation(MutableNode element);

    // Grows as script animates further elements.
    int ScriptAnimatedCount { get; }
}
