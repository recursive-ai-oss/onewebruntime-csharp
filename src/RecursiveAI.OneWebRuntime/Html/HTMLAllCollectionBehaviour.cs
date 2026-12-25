using System;
using System.Collections.Generic;
using System.Globalization;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using Document = RecursiveAI.OneWebRuntime.Dom.Document;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Html;

// HTML §2.7.2.1 HTMLAllCollection: every element of a document, in tree order.
public partial class HTMLAllCollection
{
    private readonly Document? _document;
    private LiveHtmlCollection? _elements;

    internal HTMLAllCollection(Document document)
        : this() => _document = document;

    private LiveHtmlCollection Elements => _elements ??= LiveHtmlCollection.ForFilter(_document!, static _ => true);

    /// <summary>Implements <c>length</c>: the number of elements in the document.</summary>
    public virtual partial uint Length => Elements.Length;

    /// <summary>The element at <paramref name="index"/> in tree order.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is not below <see cref="Length"/>.</exception>
    public virtual partial Element this[uint index] => Elements.Item(index) ?? throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>Implements <c>namedItem(name)</c>: the element with that <c>id</c> or name, a live collection of them when there are several, or null.</summary>
    public virtual partial Union<HTMLCollection, Element>? NamedItem(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0)
        {
            return null;
        }
        LiveHtmlCollection matches = LiveHtmlCollection.ForFilter(_document!, n => n.GetAttribute("id") == name || (HasAllName(n) && n.GetAttribute("name") == name), "id", "name");
        return matches.Length switch
        {
            0 => null,
            1 => (Union<HTMLCollection, Element>?)matches.Item(0)!,
            _ => (Union<HTMLCollection, Element>)(HTMLCollection)matches,
        };
    }

    /// <summary>Implements <c>item(nameOrIndex)</c>: an array index gives the element there, any other string is a name.</summary>
    public virtual partial Union<HTMLCollection, Element>? Item(string? nameOrIndex)
    {
        if (nameOrIndex is null)
        {
            return null;
        }
        if (uint.TryParse(nameOrIndex, NumberStyles.None, CultureInfo.InvariantCulture, out uint index) && index != uint.MaxValue
            && index.ToString(CultureInfo.InvariantCulture) == nameOrIndex)
        {
            return Elements.Item(index) is { } element ? (Union<HTMLCollection, Element>?)element : null;
        }
        return NamedItem(nameOrIndex);
    }

    /// <summary>The ids and names the collection answers to, in tree order.</summary>
    public override IReadOnlyList<string> SupportedPropertyNames
    {
        get
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var names = new List<string>();
            var scope = _document!.MNode;
            for (MutableNode n = DomHost.NextInTree(scope, scope); !n.IsNull; n = DomHost.NextInTree(n, scope))
            {
                if (n.Kind != NodeKind.Element)
                {
                    continue;
                }
                if (n.GetAttribute("id") is { Length: > 0 } id && seen.Add(id))
                {
                    names.Add(id);
                }
                if (HasAllName(n) && n.GetAttribute("name") is { Length: > 0 } name && seen.Add(name))
                {
                    names.Add(name);
                }
            }
            return names;
        }
    }

    // The elements whose name attribute the collection looks at (HTML "all"-named elements).
    private static bool HasAllName(MutableNode n) => n.Namespace == ElementNamespace.Html
        && n.LocalName is "a" or "button" or "embed" or "form" or "frame" or "frameset" or "iframe" or "img" or "input" or "map" or "meta" or "object" or "select" or "textarea";
}
