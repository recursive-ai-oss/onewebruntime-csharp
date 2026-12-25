using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// The HTML elements with one local name in a document's tree, in tree order, such as its <c>base</c> or <c>title</c> elements. The tree is
/// walked again only after such an element was inserted, removed or moved, so that a page that changes other things between reads of
/// <c>link.href</c> or <c>document.title</c> does not pay a walk for each.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal sealed class LocalNameIndex : MutationHooks
{
    private readonly MutableDocument _document;
    private readonly string _localName;
    private readonly List<MutableNode> _elements = [];
    private bool _stale = true;

    // The registration lives as long as the document: the index is owned by the document's Document object.
    private readonly System.IDisposable _registration;

    internal LocalNameIndex(MutableDocument document, string localName)
    {
        _document = document;
        _localName = localName;
        _registration = document.AddMutationHooks(this, localName);
    }

    /// <summary>How many times the tree was walked; tests use it to show that reads do not walk the tree.</summary>
    internal int Rebuilds { get; private set; }

    internal IReadOnlyList<MutableNode> Elements
    {
        get
        {
            if (_stale)
            {
                _stale = false;
                Rebuilds++;
                _elements.Clear();
                for (var n = _document.Root; !n.IsNull; n = DomHost.NextInTree(n, _document.Root))
                {
                    if (n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html && n.LocalName == _localName)
                    {
                        _elements.Add(n);
                    }
                }
            }

            return _elements;
        }
    }

    public override void InsertionSteps(MutableNode inserted) => _stale = true;

    public override void RemovingSteps(MutableNode removed, MutableNode oldParent) => _stale = true;

    public override void MovingSteps(MutableNode moved, MutableNode oldParent) => _stale = true;
}
