using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// The elements a <c>Document</c> exposes as named properties (HTML §7.2.4.1 "named access on the Document object"), kept in a table so that
/// the named getter, which script reaches on every property read of <c>document</c> (the interface is <c>[LegacyOverrideBuiltIns]</c>), costs a
/// dictionary lookup however large the tree is. The table is built on the first lookup and marked stale by mutation hooks on exactly the
/// five element types that can be exposed: an insertion or removal of one, or a change of its <c>name</c> or <c>id</c>. The next lookup
/// after that rebuilds it with one walk of the tree, so a script that reads the document in the middle of a burst of edits to other elements
/// pays nothing.
/// </summary>
internal sealed class NamedElementIndex : MutationHooks
{
    private static readonly string[] ExposedNames = ["embed", "form", "iframe", "img", "object"];

    private readonly MutableDocument _document;
    private readonly Dictionary<string, List<MutableNode>> _byName = new(StringComparer.Ordinal);
    private readonly List<string> _names = [];
    private bool _stale = true;

    // The registrations live as long as the document: the index is owned by the document's Document object.
    private readonly List<IDisposable> _registrations = [];

    internal NamedElementIndex(MutableDocument document)
    {
        _document = document;
        foreach (string local in ExposedNames)
        {
            _registrations.Add(document.AddMutationHooks(this, local));
        }
    }

    /// <summary>How many times the table was rebuilt; tests use it to show that reads do not walk the tree.</summary>
    internal int Rebuilds { get; private set; }

    /// <summary>The names in tree order: for each exposed element its name, then its id, without duplicates.</summary>
    internal IReadOnlyList<string> Names
    {
        get
        {
            Refresh();
            return [.. _names];
        }
    }

    /// <summary>The exposed elements named <paramref name="name"/>, in tree order; empty when none.</summary>
    internal IReadOnlyList<MutableNode> Lookup(string name)
    {
        Refresh();
        return _byName.TryGetValue(name, out List<MutableNode>? list) ? list : [];
    }

    /// <summary>True when <paramref name="n"/> is exposed under <paramref name="name"/> (the filter of the live collection of several).</summary>
    internal static bool IsNamed(MutableNode n, string name) => Document.NamedByAttributes(n, out string? elementName, out string? id) && (elementName == name || id == name);

    public override void InsertionSteps(MutableNode inserted) => _stale = true;

    public override void RemovingSteps(MutableNode removed, MutableNode oldParent) => _stale = true;

    public override void AttributeChangeSteps(MutableNode element, string localName, AttributeNamespace ns, string? oldValue, string? value)
    {
        if (localName is "name" or "id")
        {
            _stale = true;
        }
    }

    private void Refresh()
    {
        if (!_stale)
        {
            return;
        }

        // Cleared first: a hook that fires while the walk runs (none should, the walk only reads) would only mark the table stale again.
        _stale = false;
        Rebuilds++;
        _byName.Clear();
        _names.Clear();
        for (var n = _document.Root; !n.IsNull; n = DomHost.NextInTree(n, _document.Root))
        {
            if (!Document.NamedByAttributes(n, out string? name, out string? id))
            {
                continue;
            }

            Add(name, n);
            if (id != name)
            {
                Add(id, n);
            }
        }
    }

    private void Add(string? key, MutableNode n)
    {
        if (string.IsNullOrEmpty(key))
        {
            return;
        }

        if (!_byName.TryGetValue(key, out List<MutableNode>? list))
        {
            _byName[key] = list = [];
            _names.Add(key);
        }

        list.Add(n);
    }
}
