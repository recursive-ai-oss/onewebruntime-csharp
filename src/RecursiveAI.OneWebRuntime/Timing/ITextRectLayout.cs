using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Timing;

// A layout that can say where a whole text node is painted without the node's data being read out of the document as a new string, which
// a walk over every text of a page would otherwise do for each node at every look.
internal interface ITextRectLayout
{
    // False, leaving the list empty, for text that is nothing but white space or that the page does not show.
    bool TryGetTextRects(MutableNode text, List<LayoutRect> into);
}
