using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// Every <c>id</c> and <c>name</c> that an element a form can name has had in the document. A form's named getter is asked for every property
/// read on the form (the interface is <c>[LegacyOverrideBuiltIns]</c>), and a name that is not here matches no control of a form in the
/// document, so <c>form.action</c> or <c>form.getAttribute</c> is answered without walking the tree. The set only grows: a name that is no
/// longer carried costs one search, never a wrong answer. Built by one walk on the first lookup and fed by mutation hooks from then on.
/// </summary>
internal sealed class FormNameIndex : MutationHooks
{
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    internal FormNameIndex(MutableDocument document)
    {
        // The registration lives as long as the document.
        document.AddMutationHooks(this);
        for (var n = document.Root; !n.IsNull; n = DomHost.NextInTree(n, document.Root))
        {
            Add(n);
        }
    }

    /// <summary>False when no element in the document can be named <paramref name="name"/> by a form.</summary>
    internal bool MayBeNamed(string name) => _names.Contains(name);

    /// <summary>The elements a form's named getter can return: the listed ones, <c>img</c>, and custom elements (which may be listed).</summary>
    internal static bool CanBeNamed(MutableNode n)
    {
        if (n.Kind != NodeKind.Element || n.Namespace != ElementNamespace.Html)
        {
            return false;
        }
        string local = n.LocalName;
        return Forms.IsListedName(local) || local == "img" || local.Contains('-', StringComparison.Ordinal);
    }

    private void Add(MutableNode n)
    {
        if (CanBeNamed(n))
        {
            if (n.GetAttribute("id") is { Length: > 0 } id)
            {
                _names.Add(id);
            }
            if (n.GetAttribute("name") is { Length: > 0 } name)
            {
                _names.Add(name);
            }
        }
    }

    public override void InsertionSteps(MutableNode inserted) => Add(inserted);

    public override void AttributeChangeSteps(MutableNode element, string localName, AttributeNamespace ns, string? oldValue, string? value)
    {
        if (value is { Length: > 0 } && localName is "id" or "name" && CanBeNamed(element))
        {
            _names.Add(value);
        }
    }
}
